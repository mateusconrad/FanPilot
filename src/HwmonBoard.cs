// Motherboard access on Linux (item 28b) through the kernel's hwmon drivers (nct6775, it87, asus_ec_sensors…): the
// sensors and fans of every motherboard chip in /sys/class/hwmon, and the CPU's temperature from k10temp or coretemp.
// Needs root to write. A notebook whose fan only the embedded controller drives comes in as one more header, "Notebook
// fan", when its model has a profile (HwmonEc.cs).
//
// A header is taken by writing pwmN_enable = 1 (manual) and then a duty in pwmN (0..255); the value pwmN_enable had
// before is what "back to the BIOS" writes again. The chip keeps no curve, so, as on LhmBoard, this class runs the
// curves: once a second it reads the sensors, asks SoftwareCurveEngine for each managed header's duty and writes it.
// Safety, in order of what can go wrong:
//  - reference temperature missing or implausible -> that header goes back to the BIOS until it reads again;
//  - reading or writing the chip fails repeatedly -> every header goes back to the BIOS;
//  - FanPilot exits (Ctrl+C, SIGTERM, an unhandled exception) -> Shutdown() returns all to the BIOS;
//  - FanPilot is killed (kill -9, a crash of the runtime): the original pwmN_enable values are also in
//    /run/fanpilot/hwmon-restore.json; the next FanPilot, or "FanPilot --restore-fans" (the service's ExecStopPost),
//    writes them back (and releases a notebook's fan). /run is emptied on every boot, as the chip is reset.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

sealed class HwmonBoard : IBoard, IFollowsGpu, IReportsDuty
{
    const int FailuresBeforeRelease = 5;
    // pwmN_enable: 1 is manual on every hwmon driver; what the automatic modes are numbered varies by chip.
    const int Manual = 1;

    sealed class Header
    {
        public string Title;
        public string Key;      // chip and pwm number, e.g. hwmon/nct6798@nct6775.656/pwm2: stable across boots
        public FanCurve Curve;  // null = BIOS
        public bool OnBiosFallback;
        public double? Duty;    // what FanPilot wrote last, 0..100%; null on the BIOS
        public bool GiveBackFailing; // the BIOS should have it and the last try failed; tried again every second
        public IHwmonFanOutput Output;
        public double CriticalTemp = double.PositiveInfinity; // the CPU's temperature that forces full speed
    }

    interface IHwmonFanOutput : IFanOutput
    {
        // FanPilot has the fan, so Default() has something to undo.
        bool Taken { get; }
        // Takes over what the restore file still lists for this fan.
        void Adopt(RestoreFile leftovers);
    }

    // A chip's pwmN: taking it remembers (here and in the restore file) what pwmN_enable was before.
    sealed class PwmOutput : IHwmonFanOutput
    {
        readonly string _pwm, _enable, _tach;
        readonly RestoreFile _restore;
        long? _original; // pwmN_enable before FanPilot took the header; null while it hasn't

        public PwmOutput(HwmonFiles.Chip chip, int n, RestoreFile restore)
        {
            _pwm = chip.File("pwm" + n);
            _enable = chip.File("pwm" + n + "_enable");
            _tach = chip.File("fan" + n + "_input");
            _restore = restore;
        }

        public bool Taken { get { return _original != null; } }

        public void Adopt(RestoreFile leftovers) { _original = leftovers.OriginalOf(_enable); }

        public double Set(double percent)
        {
            long? enable = HwmonFiles.ReadLong(_enable);
            if (_original == null)
            {
                if (!enable.HasValue) throw new IOException("Could not read " + _enable + ".");
                _original = enable.Value;
                _restore.Add(_enable, _pwm, enable.Value);
            }
            if (enable != Manual) HwmonFiles.Write(_enable, Manual);
            HwmonFiles.Write(_pwm, (long)Math.Round(percent * 255 / 100));
            return percent;
        }

        public void Default()
        {
            if (_original == null) return; // never taken: the BIOS still has it
            WriteBack(_enable, _pwm, _original.Value);
            _original = null;
            _restore.Remove(_enable);
        }

        public float Rpm() { return HwmonFiles.ReadLong(_tach) ?? 0; }
    }

    // The notebook's fan: one register of the EC. A value written stays until the release one is, so there is nothing to
    // remember but that FanPilot has it.
    sealed class EcFanOutput : IHwmonFanOutput
    {
        // The EC shows a value written only some seconds later; before this, a different one means nothing.
        const double SettleSeconds = 8;
        // Checks in a row that found another value: one is the firmware after sleep, two are writes that don't land.
        const int MismatchesAllowed = 2;

        readonly IEc _ec;
        readonly EcProfile _profile;
        readonly RestoreFile _restore;
        readonly Func<double> _now;
        int? _written;
        double _writtenAt;
        bool _taken;
        int _mismatches;

        public EcFanOutput(IEc ec, EcProfile profile, RestoreFile restore, Func<double> now)
        {
            _ec = ec;
            _profile = profile;
            _restore = restore;
            _now = now;
        }

        public bool Taken { get { return _taken; } }

        // The writes don't hold: nothing more is written until a curve is set again.
        public bool Rejected { get; private set; }

        public void TryAgain() { Rejected = false; _mismatches = 0; }

        // A killed FanPilot's release failed: it is still owed.
        public void Adopt(RestoreFile leftovers) { _taken = leftovers.HasEc(_profile.Id); }

        public double Set(double percent)
        {
            if (!_taken)
            {
                _restore.AddEc(_profile.Id); // before the first write: a way back from a kill -9
                _taken = true;
            }
            int value = _profile.ValueFor(percent);
            // Written when it changes. The EC shows it only later, so the check waits; a different value then means the
            // firmware took the fan back (after sleep), or that the write did not land.
            bool differs = false;
            if (_written != null && _now() - _writtenAt >= SettleSeconds)
            {
                differs = _ec.Read(_profile.Target) != _written;
                _mismatches = differs ? _mismatches + 1 : 0;
                if (_mismatches >= MismatchesAllowed)
                {
                    Rejected = true;
                    return percent;
                }
                if (!differs) _writtenAt = _now(); // checked: the next one in SettleSeconds
            }
            if (value != _written || differs)
            {
                _ec.Write(_profile.Target, value);
                _written = value;
                _writtenAt = _now();
            }
            return percent;
        }

        public void Default()
        {
            if (!_taken) return;
            _written = null; // even if the release fails, the next Set writes again
            _mismatches = 0;
            if (!_profile.HandBack(_ec)) return; // at full speed, still FanPilot's
            _taken = false;
            _restore.RemoveEc(_profile.Id);
        }

        public float Rpm() { return 0; } // the EC's reading is not in RPM
    }

    sealed class Temp
    {
        public string Path;
        public string Title;
    }

    readonly string _root;
    readonly object _sync = new object();
    readonly ManualResetEvent _stop = new ManualResetEvent(false);
    readonly SoftwareCurveEngine _engine = new SoftwareCurveEngine();
    readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    readonly RestoreFile _restore;
    readonly Func<double> _now;
    double _lastApply;
    List<HwmonFiles.Chip> _boardChips = new List<HwmonFiles.Chip>();
    HwmonFiles.Chip _cpuChip;
    List<Temp> _temps = new List<Temp>();
    List<Header> _headers = new List<Header>();
    List<SensorReading> _readings = new List<SensorReading>();
    List<float> _tempValues = new List<float>(), _rpmValues = new List<float>();
    readonly Func<string, IEc> _openEc;
    IEc _ec;
    // The CPU's energy counter (RAPL) at the last reading, for its power.
    long? _lastEnergy;
    double _lastEnergyAt;
    int _failures;
    bool _released;

    public string BackendName { get { return "Linux hwmon"; } }
    public bool HardwareCurves { get { return false; } }
    public Msg Notice { get; private set; }
    public bool FanControlSupported { get { lock (_sync) return _headers.Count > 0; } }
    public string[] TempInputTitles { get; private set; }
    public string BoardName { get; private set; }
    // The GPU's temperature now, for curves that follow it (item 25); FanPilotHost sets it once the GPU is open.
    public Func<double?> GpuTemp { get; set; }
    public string Chips { get { lock (_sync) return string.Join(", ", _boardChips.Select(c => c.Name)); } }

    // root: "/" (the tests: a fake one). restoreLeftovers: a FanPilot that was killed left headers taken, and this one
    // gives them back first; --diagnose, which only reads (another FanPilot may be running), doesn't. loop: the
    // once-a-second thread (the tests call Tick themselves).
    // openEc and clock: the tests' fake EC and time.
    public HwmonBoard(string root = "/", bool restoreLeftovers = true, bool loop = true, Func<string, IEc> openEc = null, Func<double> clock = null)
    {
        _openEc = openEc ?? OpenEc;
        _now = clock ?? (() => _clock.Elapsed.TotalSeconds);
        _root = root;
        _restore = new RestoreFile(RestorePath(root));
        TempInputTitles = new string[0];
        BoardName = Platform.BoardName;
        if (restoreLeftovers)
        {
            int handed = RestoreFans(root, _openEc);
            _restore.Load(); // what could not be handed back stays on disk and is tried again
            if (handed > 0) Log.Warn("The previous FanPilot ended without shutting down cleanly: " + handed + " fan(s) handed back to the BIOS.");
        }
        Open();
        if (loop) new Thread(Loop) { IsBackground = true, Name = "hwmon" }.Start();
    }

    static IEc OpenEc(string root) { return new PortEc(new DevPort(root)); }

    internal static string RestorePath(string root) { return Path.Combine(root, "run", "fanpilot", "hwmon-restore.json"); }

    void Open()
    {
        var chips = HwmonFiles.Chips(_root);
        var board = chips.Where(HwmonFiles.IsBoard).ToList();
        var cpu = chips.FirstOrDefault(c => HwmonFiles.IsCpu(c.Name));

        // Reference sensors for curves: the CPU first (what most curves follow), then the board's own inputs.
        var temps = new List<Temp>();
        string cpuTemp = cpu == null ? null : CpuTempFile(cpu);
        if (cpuTemp != null) temps.Add(new Temp { Path = cpuTemp, Title = "CPU" });
        foreach (var chip in board)
            foreach (int n in chip.Indexes("temp"))
                temps.Add(new Temp { Path = chip.File("temp" + n + "_input"), Title = chip.Label("temp", n) ?? "Temp " + n });
        var titles = new List<string>();
        foreach (var t in temps)
        {
            string unique = t.Title;
            for (int n = 2; titles.Contains(unique); n++) unique = t.Title + " (" + n + ")";
            titles.Add(unique);
            t.Title = unique;
        }

        // A header needs pwmN and pwmN_enable: without the second, the driver can't hand it back to the BIOS.
        var headers = new List<Header>();
        foreach (var chip in board)
            foreach (int n in chip.Indexes("pwm").Where(n => File.Exists(chip.File("pwm" + n + "_enable"))))
            {
                string title = chip.Label("fan", n) ?? "Fan " + n;
                if (board.Count > 1) title = chip.Name + " " + title;
                headers.Add(new Header { Title = title, Key = "hwmon/" + chip.Key + "/pwm" + n, Output = new PwmOutput(chip, n, _restore) });
            }

        Msg ecNotice = null;
        var profile = EcProfile.For(_root);
        if (profile != null)
        {
            if (EcProfile.NbfcRunning(_root)) ecNotice = new Msg("board.ec.nbfc");
            else
            {
                try
                {
                    _ec = _openEc(_root); // opening touches nothing; the EC is only written once a curve is set
                    headers.Add(new Header { Title = "Notebook fan", Key = "ec/" + profile.Id, CriticalTemp = profile.CriticalTemp,
                        Output = new EcFanOutput(_ec, profile, _restore, _now) });
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    ecNotice = new Msg("board.ec.noAccess", "detail", ex.Message);
                }
            }
        }

        // Left over by a restore that failed: these are still FanPilot's, with no curve, so the loop gives them back.
        foreach (var h in headers) h.Output.Adopt(_restore);

        lock (_sync)
        {
            _boardChips = board;
            _cpuChip = cpu;
            _temps = temps;
            _headers = headers;
            TempInputTitles = titles.ToArray();
            // On a notebook with a profile, the missing motherboard chip is no news.
            Notice = ecNotice ?? (_ec != null ? null : NoticeFor(board, headers, HwmonFiles.LoadedModules(_root)));
            Refresh(); // so the first curve applied already sees real temperatures
        }
        Log.Info("Linux hwmon: board " + (BoardName.Length > 0 ? BoardName : "?") + "; chips: " +
                 (board.Count > 0 ? string.Join(", ", board.Select(c => c.Key)) : "none") + "; CPU: " + (cpu != null ? cpu.Name : "none") + "; " +
                 headers.Count + " fans that can be controlled; " + temps.Count + " temperature sensors");
    }

    static Msg NoticeFor(List<HwmonFiles.Chip> board, List<Header> headers, List<string> modules)
    {
        if (board.Count == 0)
        {
            // A board driver loaded with no chip of its own: the BIOS keeps it (ACPI), or it needs telling (it87).
            string module = HwmonFiles.BoardModules.FirstOrDefault(modules.Contains);
            return module != null ? new Msg("board.hwmon.loadedNoChip", "module", module) : new Msg("board.hwmon.noChip");
        }
        if (headers.Count == 0) return new Msg("board.hwmon.noControl", "chips", string.Join(", ", board.Select(c => c.Name)));
        return null;
    }

    // Intel: "Package id 0"; AMD: "Tctl" (what the CPU's own fan control follows) or "Tdie"; else its first temperature.
    static string CpuTempFile(HwmonFiles.Chip cpu)
    {
        var temps = cpu.Indexes("temp");
        foreach (string label in new[] { "Package id 0", "Tctl", "Tdie" })
            foreach (int n in temps)
                if (cpu.Label("temp", n) == label) return cpu.File("temp" + n + "_input");
        return temps.Count > 0 ? cpu.File("temp" + temps[0] + "_input") : null;
    }

    void Loop()
    {
        while (!_stop.WaitOne(0))
        {
            Tick();
            _stop.WaitOne(1000);
        }
    }

    // One second of the loop: read, then apply the curves.
    internal void Tick()
    {
        try
        {
            lock (_sync)
            {
                if (_released) return;
                Refresh();
                ApplyCurves();
            }
            if (_failures >= FailuresBeforeRelease) Log.Info("Linux hwmon answering again: FanPilot's curves applied again.");
            _failures = 0;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            // The log records the transitions (first failure, hand-back, recovery), not every failed second.
            if (++_failures == 1) Log.Warn("Linux hwmon: " + ex.Message);
            if (_failures == FailuresBeforeRelease)
                Log.Error("Linux hwmon failed " + _failures + " times in a row: fans handed back to the BIOS until it answers again. Last error: " + ex.Message);
            if (_failures >= FailuresBeforeRelease) lock (_sync) foreach (var h in _headers) GiveBack(h);
        }
    }

    void Refresh()
    {
        var readings = new List<SensorReading>();
        // The panel's tiles look for these three by id (see wwwroot/app.js renderTiles).
        double? cpuTemp = _temps.Count > 0 && _temps[0].Title == "CPU" ? Celsius(_temps[0].Path) : null;
        if (cpuTemp.HasValue) readings.Add(Reading("Temperature", "cpu-temp", "CPU", cpuTemp.Value, "°C"));
        double? power = CpuPower();
        if (power.HasValue) readings.Add(Reading("Power", "cpu-power", "CPU Package", power.Value, "W"));
        double? clock = CpuClock();
        if (clock.HasValue) readings.Add(Reading("Frequency", "cpu-clock", "CPU", clock.Value, "MHz"));

        foreach (var chip in _boardChips)
        {
            foreach (int n in chip.Indexes("temp"))
            {
                double? t = Celsius(chip.File("temp" + n + "_input"));
                if (t.HasValue) readings.Add(Reading("Temperature", "hwmon/" + chip.Key + "/temp" + n, chip.Label("temp", n) ?? "Temp " + n, t.Value, "°C"));
            }
            foreach (int n in chip.Indexes("fan"))
            {
                long? rpm = HwmonFiles.ReadLong(chip.File("fan" + n + "_input"));
                if (rpm.HasValue) readings.Add(Reading("Fan", "hwmon/" + chip.Key + "/fan" + n, chip.Label("fan", n) ?? "Fan " + n, rpm.Value, "RPM"));
            }
            foreach (int n in chip.Indexes("in"))
            {
                long? mv = HwmonFiles.ReadLong(chip.File("in" + n + "_input"));
                if (mv.HasValue) readings.Add(Reading("Voltage", "hwmon/" + chip.Key + "/in" + n, chip.Label("in", n) ?? "in" + n, mv.Value / 1000.0, "V"));
            }
        }
        CpuRoles.Assign(readings, null, false, null); // the "CPU" reading here is already the package (Tctl, Package id 0)
        _readings = readings;
        _tempValues = _temps.Select(t => { double? c = Celsius(t.Path); return c.HasValue ? (float)c.Value : float.NaN; }).ToList();
        _rpmValues = _headers.Select(h => h.Output.Rpm()).ToList();
    }

    static double? Celsius(string path)
    {
        long? milli = HwmonFiles.ReadLong(path);
        return milli.HasValue ? milli.Value / 1000.0 : (double?)null;
    }

    // RAPL's energy counter for the CPU package (Intel, and AMD on recent kernels), in microjoules: the power is what it
    // grew by since the last reading. Only root can read it.
    double? CpuPower()
    {
        string dir = Path.Combine(_root, "sys", "class", "powercap", "intel-rapl:0");
        long? energy = HwmonFiles.ReadLong(Path.Combine(dir, "energy_uj"));
        double now = _clock.Elapsed.TotalSeconds;
        long? last = _lastEnergy;
        double dt = now - _lastEnergyAt;
        _lastEnergy = energy;
        _lastEnergyAt = now;
        if (!energy.HasValue || !last.HasValue || dt < 0.2) return null;
        long grew = energy.Value - last.Value;
        if (grew < 0) grew += HwmonFiles.ReadLong(Path.Combine(dir, "max_energy_range_uj")) ?? 0; // the counter wrapped
        return grew >= 0 ? grew / dt / 1e6 : (double?)null;
    }

    // The fastest core now, from cpufreq (kHz).
    double? CpuClock()
    {
        string dir = Path.Combine(_root, "sys", "devices", "system", "cpu");
        if (!Directory.Exists(dir)) return null;
        long max = 0;
        foreach (string cpu in Directory.GetDirectories(dir, "cpu*"))
        {
            long? khz = HwmonFiles.ReadLong(Path.Combine(cpu, "cpufreq", "scaling_cur_freq"));
            if (khz.HasValue && khz.Value > max) max = khz.Value;
        }
        return max > 0 ? max / 1000.0 : (double?)null;
    }

    static SensorReading Reading(string type, string id, string title, double value, string unit)
    {
        return new SensorReading { Id = type.ToLowerInvariant() + "-" + id, Type = type, Title = title, Value = Math.Round(value, 3), Unit = unit };
    }

    // Re-asserted every second, which also undoes the BIOS taking a header back (after sleep, for instance).
    void ApplyCurves()
    {
        double now = _clock.Elapsed.TotalSeconds, dt = now - _lastApply;
        _lastApply = now;
        for (int i = 0; i < _headers.Count; i++)
        {
            var h = _headers[i];
            if (h.Curve == null) { GiveBack(h); continue; } // a hand-back that failed is tried again
            var ec = h.Output as EcFanOutput;
            if (ec != null && ec.Rejected) { GiveBack(h); continue; }
            var gpuTemp = GpuTemp;
            double t = SoftwareCurveEngine.SourceTemp(h.Curve, _tempValues, gpuTemp == null ? null : gpuTemp());
            double? duty = _engine.Next(i, h.Curve, t, dt);
            if (duty == null)
            {
                if (!h.OnBiosFallback) Log.Warn("Fan " + h.Title + ": no valid reading from the reference sensor; on the BIOS until it comes back.");
                h.OnBiosFallback = true;
                GiveBack(h);
                continue;
            }
            if (h.OnBiosFallback) Log.Info("Fan " + h.Title + ": the reference sensor is back; FanPilot's curve applied again.");
            h.OnBiosFallback = false;
            if (_temps[0].Title == "CPU" && _tempValues[0] >= h.CriticalTemp) duty = 100;
            h.Duty = h.Output.Set(Math.Max(0, Math.Min(100, duty.Value)));
            h.GiveBackFailing = false; // the curve has it again
            if (ec != null && ec.Rejected)
            {
                Log.Error("Fan " + h.Title + ": the embedded controller does not keep what is written; handed back to the BIOS.");
                GiveBack(h);
            }
        }
    }

    void GiveBack(Header h)
    {
        if (!h.Output.Taken) return;
        try
        {
            h.Output.Default();
            if (h.Output.Taken) // a notebook's fan whose release was refused: left at full speed
            {
                h.Duty = 100;
                GiveBackFailed(h, "left at full speed");
                return;
            }
            h.Duty = null;
            if (h.GiveBackFailing) Log.Info("Fan " + h.Title + ": handed back to the BIOS.");
            h.GiveBackFailing = false;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            h.Duty = null;
            GiveBackFailed(h, ex.Message);
        }
    }

    // Logged once, not every second it is tried again.
    static void GiveBackFailed(Header h, string detail)
    {
        if (!h.GiveBackFailing) Log.Warn("Fan " + h.Title + ": could not hand it back to the BIOS: " + detail);
        h.GiveBackFailing = true;
    }

    // A header that was already on manual before FanPilot (another tool's, or a FanPilot killed before the restore file
    // existed) has no automatic mode to go back to: full speed is the safe hand-back.
    static void WriteBack(string enable, string pwm, long original)
    {
        if (original == Manual) HwmonFiles.Write(pwm, 255);
        else HwmonFiles.Write(enable, original);
    }

    // What a FanPilot that was killed left taken goes back to how it was. Returns how many headers it handed back.
    // FanPilot --restore-fans (the service's ExecStopPost) and every start of HwmonBoard run it.
    public static int RestoreFans(string root = "/", Func<string, IEc> openEc = null)
    {
        var file = new RestoreFile(RestorePath(root));
        var failed = new List<RestoreFile.Entry>();
        int handed = 0;
        foreach (var e in file.Entries())
        {
            try
            {
                if (e.Ec == null) WriteBack(e.Enable, e.Pwm, e.Original);
                else
                {
                    // Only on the model the profile is for, whatever the file says.
                    var profile = EcProfile.For(root);
                    if (profile == null || profile.Id != e.Ec) continue;
                    using (var ec = (openEc ?? OpenEc)(root))
                        if (!profile.HandBack(ec)) throw new IOException("The release was refused; the fan is at full speed.");
                }
                handed++;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                failed.Add(e);
                Log.Warn("Could not hand " + (e.Ec ?? e.Pwm) + " back to the BIOS: " + ex.Message);
            }
        }
        file.Keep(failed);
        return handed;
    }

    public List<Msg> ControlProblems()
    {
        lock (_sync)
        {
            var problems = _headers.Where(h => h.Curve != null && h.OnBiosFallback)
                .Select(h => new Msg("board.problem.sensor", "fan", h.Title)).ToList();
            problems.AddRange(_headers.Where(h => h.GiveBackFailing).Select(h => new Msg("board.problem.giveBack", "fan", h.Title)));
            problems.AddRange(_headers.Where(h => h.Output is EcFanOutput && ((EcFanOutput)h.Output).Rejected)
                .Select(h => new Msg("board.problem.ecRejected", "fan", h.Title)));
            if (_failures >= FailuresBeforeRelease) problems.Add(new Msg("board.problem.hwmon"));
            return problems;
        }
    }

    public int CountFans() { lock (_sync) return _headers.Count; }

    public List<double?> Duties() { lock (_sync) return _headers.Select(h => h.Output.Taken ? h.Duty : null).ToList(); }

    public List<SensorReading> ReadSensors() { lock (_sync) return _readings.ToList(); }

    public void ReadFanTach(out List<float> temps, out List<float> rpms)
    {
        lock (_sync) { temps = _tempValues.ToList(); rpms = _rpmValues.ToList(); }
    }

    public FanCurve GetCurve(int index)
    {
        lock (_sync)
        {
            if (index < 0 || index >= _headers.Count) throw new UserError("err.fanMissing");
            var h = _headers[index];
            if (h.Curve == null)
                return new FanCurve { Index = index, Key = h.Key, Title = h.Title, Mode = FanCurve.BiosMode, TempInput = 0, DeltaT = 1 };
            var c = FanCurve.FromDictionary(h.Curve.ToDictionary());
            c.Title = h.Title;
            c.Key = h.Key;
            return c;
        }
    }

    public List<FanCurve> GetCurves()
    {
        int n = CountFans();
        var list = new List<FanCurve>();
        for (int i = 0; i < n; i++) list.Add(GetCurve(i));
        return list;
    }

    public FanCurve SetCurve(FanCurve curve)
    {
        lock (_sync)
        {
            if (_released) throw new Unavailable("board.closing");
            if (curve.Index < 0 || curve.Index >= _headers.Count) throw new UserError("err.fanMissing");
            var h = _headers[curve.Index];
            _engine.Reset(curve.Index);
            if (h.Output is EcFanOutput) ((EcFanOutput)h.Output).TryAgain();
            if (curve.IsBios || curve.Points.Count == 0)
            {
                h.Curve = null;
                h.OnBiosFallback = false;
                GiveBack(h);
            }
            else
            {
                if (curve.Points.Count < 3 || Math.Round(curve.Points[curve.Points.Count - 1][1]) != 255)
                    throw new UserError("err.curve.shape");
                if (curve.TempInput < 0 || curve.TempInput >= _temps.Count) throw new UserError("err.tempInput");
                h.Curve = FanCurve.FromDictionary(curve.ToDictionary());
                h.Curve.Index = curve.Index;
                try { ApplyCurves(); } // take effect now, not on the next tick
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    h.Curve = null;
                    GiveBack(h);
                    throw new Unavailable("board.hwmon.writeFailed", "fan", h.Title, "detail", ex.Message);
                }
            }
        }
        return GetCurve(curve.Index);
    }

    // Every exit path FanPilot can see ends here: stop the loop and give each header back to the BIOS.
    public void Shutdown()
    {
        lock (_sync)
        {
            if (_released) return;
            _released = true;
            _stop.Set();
            int handed = 0;
            foreach (var h in _headers) if (h.Output.Taken) { GiveBack(h); handed++; }
            if (handed > 0) Log.Info("Linux hwmon: " + handed + " fan(s) handed back to the BIOS.");
            if (_ec != null) _ec.Dispose();
        }
    }

    // /run/fanpilot/hwmon-restore.json: each header FanPilot has taken and its pwmN_enable before (or the profile of the
    // notebook's fan), written before the first duty, so that a FanPilot killed with kill -9 leaves a way back.
    sealed class RestoreFile
    {
        public sealed class Entry
        {
            public string Enable, Pwm;
            public long Original;
            public string Ec; // the profile of a notebook's fan; the three above are then empty
        }

        readonly string _path;
        readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>();

        public RestoreFile(string path) { _path = path; }

        public void Add(string enable, string pwm, long original)
        {
            _entries[enable] = new Entry { Enable = enable, Pwm = pwm, Original = original };
            Save();
        }

        public void Remove(string enable)
        {
            if (_entries.Remove(enable)) Save();
        }

        public void AddEc(string profile)
        {
            _entries["ec/" + profile] = new Entry { Ec = profile };
            Save();
        }

        public void RemoveEc(string profile) { Remove("ec/" + profile); }

        void Save()
        {
            if (_entries.Count == 0) { Delete(); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            DataFile.WriteAtomic(_path, new Dictionary<string, object> {
                { "headers", _entries.Values.Select(e => e.Ec != null ? new Dictionary<string, object> { { "ec", e.Ec } }
                    : new Dictionary<string, object> { { "enable", e.Enable }, { "pwm", e.Pwm }, { "original", e.Original } }).ToList() }
            });
        }

        public List<Entry> Entries()
        {
            if (!File.Exists(_path)) return new List<Entry>();
            Dictionary<string, object> d;
            try { d = Json.ParseObject(File.ReadAllText(_path)); }
            catch (Exception ex) when (ex is IOException || ex is FormatException)
            {
                Log.Warn("Unreadable " + _path + ": " + ex.Message);
                return new List<Entry>();
            }
            var list = new List<Entry>();
            foreach (object o in Json.ToList(Json.Get(d, "headers") ?? new object[0]))
            {
                var e = o as Dictionary<string, object>;
                string ec = e == null ? "" : Json.GetString(e, "ec", "");
                if (ec.Length > 0) { list.Add(new Entry { Ec = ec }); continue; }
                int original = e == null ? -1 : Json.GetInt(e, "original", -1);
                if (original < 0) continue;
                list.Add(new Entry { Enable = Json.GetString(e, "enable", ""), Pwm = Json.GetString(e, "pwm", ""), Original = original });
            }
            return list;
        }

        public void Load()
        {
            foreach (var e in Entries()) _entries[e.Ec != null ? "ec/" + e.Ec : e.Enable] = e;
        }

        public long? OriginalOf(string enable)
        {
            Entry e;
            return _entries.TryGetValue(enable, out e) ? e.Original : (long?)null;
        }

        public bool HasEc(string profile) { return _entries.ContainsKey("ec/" + profile); }

        // Only these stay on disk (none: no file).
        public void Keep(List<Entry> entries)
        {
            _entries.Clear();
            foreach (var e in entries) _entries[e.Ec != null ? "ec/" + e.Ec : e.Enable] = e;
            Save();
        }

        public void Delete()
        {
            _entries.Clear();
            try { File.Delete(_path); File.Delete(_path + ".bak"); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
        }
    }
}

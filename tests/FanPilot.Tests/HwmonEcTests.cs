// Item 31: the notebook's fan through the embedded controller, against a fake EC and the fake /sys of HwmonBoardTests.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

// The firmware's own value is 69; writing 255 gives it the fan back.
sealed class FakeEc : IEc
{
    public const int Firmware = 69;
    public int Target = Firmware;
    public readonly List<int> Writes = new List<int>();
    public Func<int, bool> Refuses = value => false;
    public bool Ignores; // takes writes and keeps its own value

    public int Read(int register) { return register == 0x2F || register == 0x2E ? Target : 0; }

    public void Write(int register, int value)
    {
        Assert.Equal(0x2F, register);
        if (Refuses(value)) throw new IOException("refused");
        Writes.Add(value);
        if (!Ignores) Target = value == 255 ? Firmware : value;
    }

    public void Dispose() { }
}

// The ports of an EC that answers the ACPI protocol, or never does (Busy).
sealed class FakePorts : IPorts
{
    public readonly byte[] Registers = new byte[256];
    public readonly List<byte> Commands = new List<byte>();
    public int Busy; // this many status reads report the input buffer full
    readonly List<byte> _data = new List<byte>();
    byte? _output;

    public void Leave(byte value) { _output = value; }

    public byte In(int port)
    {
        if (port == 0x62) { byte v = _output.Value; _output = null; return v; }
        if (Busy > 0) { Busy--; return 0x02; }
        return (byte)(_output != null ? 0x01 : 0);
    }

    public void Out(int port, byte value)
    {
        if (port == 0x66) { Commands.Add(value); _data.Clear(); return; }
        _data.Add(value);
        if (Commands.Last() == 0x80) _output = Registers[value];
        else if (_data.Count == 2) Registers[_data[0]] = _data[1];
    }

    public void Dispose() { }
}

public sealed class HwmonEcTests : IDisposable
{
    readonly FakeSys _sys = new FakeSys();
    readonly FakeEc _ec = new FakeEc();
    double _now;

    public void Dispose() { _sys.Dispose(); }

    void Notebook(string product = "HP EliteBook 840 G3")
    {
        string dmi = Path.Combine(_sys.Root, "sys", "class", "dmi", "id");
        Directory.CreateDirectory(dmi);
        File.WriteAllText(Path.Combine(dmi, "product_name"), product + "\n");
        _sys.K10temp();
    }

    HwmonBoard Open() { return new HwmonBoard(_sys.Root, true, false, root => _ec, () => _now); }

    void Cpu(int celsius)
    {
        File.WriteAllText(Path.Combine(_sys.Root, "sys", "class", "hwmon", "hwmon1", "temp1_input"), celsius * 1000 + "\n");
    }

    // 80/255 at 30 °C, 160/255 at 60 °C, full at 95 °C: past the profile's critical temperature, to tell the two apart.
    static FanCurve Curve()
    {
        return new FanCurve { Index = 0, TempInput = 0, Mode = "SmartFanMode", DeltaT = 1,
            Points = new List<double[]> { new[] { 30.0, 80 }, new[] { 60.0, 160 }, new[] { 95.0, 255 } } };
    }

    static EcProfile Profile { get { return EcProfile.All[0]; } }

    string RestorePath { get { return HwmonBoard.RestorePath(_sys.Root); } }

    [Fact]
    public void TheScaleGoesFromSlowestToFastestAndNeverBelowALine()
    {
        Assert.Equal(164, Profile.ValueFor(0));
        Assert.Equal(40, Profile.ValueFor(100));
        Assert.Equal(40, Profile.ValueFor(150));
        for (int p = 0; p <= 100; p += 5)
            Assert.True(Profile.ValueFor(p) <= 164 - 124 * p / 100.0 + 0.5, p + "%");
    }

    [Fact]
    public void AProfiledNotebookHasOneFanAndNothingIsWrittenUntilACurve()
    {
        Notebook();
        var b = Open();
        Assert.Equal(1, b.CountFans());
        Assert.Null(b.Notice);
        var curve = b.GetCurve(0);
        Assert.Equal("Notebook fan", curve.Title);
        Assert.Equal("ec/hp-elitebook-840-g3", curve.Key);
        Assert.True(curve.IsBios);
        b.Tick();
        b.Shutdown();
        Assert.Empty(_ec.Writes);
        Assert.False(File.Exists(RestorePath));
    }

    [Fact]
    public void OtherModelsNeverTouchTheEc()
    {
        Notebook("HP EliteBook 850 G3");
        bool opened = false;
        var b = new HwmonBoard(_sys.Root, true, false, root => { opened = true; return _ec; });
        Assert.Equal(0, b.CountFans());
        Assert.False(opened);
    }

    [Fact]
    public void TheCurveWritesTheSpeedAndTheBiosModeReleases()
    {
        Notebook();
        var b = Open();
        b.SetCurve(Curve());
        Assert.Equal(Profile.ValueFor(b.Duties()[0].Value), _ec.Target);
        Assert.True(File.Exists(RestorePath));
        b.SetCurve(new FanCurve { Index = 0, Mode = FanCurve.BiosMode });
        Assert.Equal(255, _ec.Writes.Last());
        Assert.Equal(FakeEc.Firmware, _ec.Target);
        Assert.Null(b.Duties()[0]);
        Assert.False(File.Exists(RestorePath));
    }

    [Fact]
    public void WritesAgainWhenTheFirmwareTookTheFanBackButNotWhileTheEcSettles()
    {
        Notebook();
        var b = Open();
        b.SetCurve(Curve());
        int asked = _ec.Target;
        _now = 1;
        _ec.Target = FakeEc.Firmware; // as the read looks right after a write
        b.Tick();
        Assert.Single(_ec.Writes);
        _now = 10;
        b.Tick();
        Assert.Equal(new[] { asked, asked }, _ec.Writes);
        _now = 20;
        b.Tick();
        Assert.Equal(2, _ec.Writes.Count);
    }

    [Fact]
    public void ACriticalCpuMeansFullSpeed()
    {
        Notebook();
        var b = Open();
        b.SetCurve(Curve());
        Cpu(85);
        b.Tick();
        Assert.Equal(40, _ec.Target);
        Assert.Equal(100, b.Duties()[0]);
    }

    [Fact]
    public void ShutdownReleases()
    {
        Notebook();
        var b = Open();
        b.SetCurve(Curve());
        b.Shutdown();
        Assert.Equal(255, _ec.Writes.Last());
        Assert.False(File.Exists(RestorePath));
    }

    [Fact]
    public void RepeatedFailuresRelease()
    {
        Notebook();
        var b = Open();
        b.SetCurve(Curve());
        _ec.Refuses = value => value != 255 && value != 40;
        Cpu(70); // a new value to write
        for (int i = 0; i < 5; i++) { _now += 20; b.Tick(); }
        Assert.Equal(255, _ec.Writes.Last());
    }

    [Fact]
    public void ARefusedReleaseLeavesTheFanAtFullSpeedAndTheWayBackOnDisk()
    {
        Notebook();
        var b = Open();
        b.SetCurve(Curve());
        _ec.Refuses = value => value == 255;
        b.Shutdown();
        Assert.Equal(40, _ec.Target);
        Assert.True(File.Exists(RestorePath));
    }

    [Fact]
    public void RestoreFansReleasesWhatAKilledFanPilotLeft()
    {
        Notebook();
        Open().SetCurve(Curve()); // and never shut down
        Assert.Equal(1, HwmonBoard.RestoreFans(_sys.Root, root => _ec));
        Assert.Equal(255, _ec.Writes.Last());
        Assert.False(File.Exists(RestorePath));
    }

    [Fact]
    public void TheNextStartReleasesToo()
    {
        Notebook();
        Open().SetCurve(Curve());
        Open();
        Assert.Equal(255, _ec.Writes.Last());
    }

    [Fact]
    public void WithoutAccessThereIsNoFanAndTheNoticeSaysWhy()
    {
        Notebook();
        var b = new HwmonBoard(_sys.Root, true, false, root => { throw new UnauthorizedAccessException("lockdown"); });
        Assert.Equal(0, b.CountFans());
        Assert.Equal("board.ec.noAccess", b.Notice.Key);
    }

    [Fact]
    public void LeavesTheFanToNbfc()
    {
        Notebook();
        string proc = Path.Combine(_sys.Root, "proc", "812");
        Directory.CreateDirectory(proc);
        File.WriteAllText(Path.Combine(proc, "comm"), "nbfc_service\n");
        var b = Open();
        Assert.Equal(0, b.CountFans());
        Assert.Equal("board.ec.nbfc", b.Notice.Key);
    }

    [Fact]
    public void ARefusedReleaseIsTriedAgainEverySecond()
    {
        Notebook();
        var b = Open();
        b.SetCurve(Curve());
        _ec.Refuses = value => value == 255;
        b.SetCurve(new FanCurve { Index = 0, Mode = FanCurve.BiosMode });
        Assert.Equal(40, _ec.Target);
        Assert.Equal(100, b.Duties()[0]);
        Assert.Contains(b.ControlProblems(), p => p.Key == "board.problem.giveBack");
        _ec.Refuses = value => false;
        b.Tick();
        Assert.Equal(FakeEc.Firmware, _ec.Target);
        Assert.Null(b.Duties()[0]);
        Assert.Empty(b.ControlProblems());
        Assert.False(File.Exists(RestorePath));
    }

    [Fact]
    public void AFailedRestoreStaysOnDiskAndTheNextStartFinishesIt()
    {
        Notebook();
        Open().SetCurve(Curve());
        _ec.Refuses = value => true;
        Assert.Equal(0, HwmonBoard.RestoreFans(_sys.Root, root => _ec));
        Assert.True(File.Exists(RestorePath));
        var b = Open(); // still refused: the file stays and the board keeps trying
        Assert.True(File.Exists(RestorePath));
        _ec.Refuses = value => false;
        b.Tick();
        Assert.Equal(255, _ec.Writes.Last());
        Assert.False(File.Exists(RestorePath));
    }

    [Fact]
    public void WritesThatDoNotHoldStopAfterTwoChecks()
    {
        Notebook();
        var b = Open();
        _ec.Ignores = true;
        b.SetCurve(Curve());
        for (int i = 1; i <= 4; i++) { _now = i * 10; b.Tick(); }
        Assert.Equal(3, _ec.Writes.Count); // the curve's, once again, and the release
        Assert.Equal(255, _ec.Writes.Last());
        Assert.Contains(b.ControlProblems(), p => p.Key == "board.problem.ecRejected");
    }

    [Fact]
    public void AReadDropsAByteNobodyCollected()
    {
        var ports = new FakePorts();
        ports.Registers[0x2F] = 69;
        ports.Leave(123);
        Assert.Equal(69, new PortEc(ports, 0).Read(0x2F));
    }

    [Fact]
    public void TheProtocolReadsAndWritesAndRetries()
    {
        var ports = new FakePorts();
        var ec = new PortEc(ports, 0);
        ec.Write(0x2F, 40);
        Assert.Equal(40, ports.Registers[0x2F]);
        ports.Busy = 2;
        Assert.Equal(40, ec.Read(0x2F));
        Assert.All(ports.Commands, c => Assert.Contains(c, new byte[] { 0x80, 0x81 }));
        ports.Busy = int.MaxValue;
        Assert.Throws<IOException>(() => ec.Read(0x2F));
    }
}

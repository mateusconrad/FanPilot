// Notebook fans on Linux (item 31): where no hwmon driver offers pwmN, the fan belongs to the embedded controller, and
// FanPilot talks to it with the ACPI protocol on ports 0x62/0x66, through /dev/port. Only on a model with a profile
// measured on the hardware; on any other machine the EC is never touched. Secure Boot's lockdown closes /dev/port: then
// there is no fan.
// Known risk: the kernel's ACPI driver uses the same ports (battery, temperature, keys), and its lock is inside the
// kernel, out of reach from here. A transaction of the two interleaved can fail (tried again), or put a byte of one
// into the other: a value in the wrong register. Writing only when the speed changes keeps the exposure small; it
// does not remove it.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32.SafeHandles;

interface IEc : IDisposable
{
    int Read(int register);
    void Write(int register, int value);
}

interface IPorts : IDisposable
{
    byte In(int port);
    void Out(int port, byte value);
}

sealed class DevPort : IPorts
{
    readonly SafeFileHandle _handle;
    readonly byte[] _byte = new byte[1];

    public static string PathIn(string root) { return Path.Combine(root, "dev", "port"); }

    public DevPort(string root)
    {
        _handle = File.OpenHandle(PathIn(root), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
    }

    public byte In(int port)
    {
        if (RandomAccess.Read(_handle, _byte, port) != 1) throw new IOException("Could not read port " + port + ".");
        return _byte[0];
    }

    public void Out(int port, byte value)
    {
        _byte[0] = value;
        RandomAccess.Write(_handle, _byte, port);
    }

    public void Dispose() { _handle.Dispose(); }
}

// The ACPI embedded controller's own protocol. Not thread safe: HwmonBoard calls it under its lock.
sealed class PortEc : IEc
{
    const int Data = 0x62, Command = 0x66;
    const int OutputFull = 0x01, InputFull = 0x02;
    const byte ReadCommand = 0x80, WriteCommand = 0x81;
    const int Attempts = 5;

    readonly IPorts _ports;
    readonly TimeSpan _timeout;

    public PortEc(IPorts ports, int timeoutMs = 50) { _ports = ports; _timeout = TimeSpan.FromMilliseconds(timeoutMs); }

    public int Read(int register)
    {
        return Retry("read", register, () =>
        {
            DropStaleByte();
            Send(Command, ReadCommand);
            Send(Data, (byte)register);
            Wait(OutputFull, true);
            return _ports.In(Data);
        });
    }

    public void Write(int register, int value)
    {
        Retry("write", register, () =>
        {
            Send(Command, WriteCommand);
            Send(Data, (byte)register);
            Send(Data, (byte)value);
            Wait(InputFull, false);
            return 0;
        });
    }

    int Retry(string what, int register, Func<int> transaction)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { return transaction(); }
            catch (TimeoutException)
            {
                if (attempt == Attempts) throw new IOException("The embedded controller did not answer a " + what + " of register 0x" + register.ToString("X2") + ".");
                System.Threading.Thread.Sleep(10);
            }
        }
    }

    // A byte nobody collected would be taken for this read's answer. The kernel takes its own within microseconds, so
    // only one still there after the whole timeout is thrown away.
    void DropStaleByte()
    {
        try { Wait(OutputFull, false); }
        catch (TimeoutException) { _ports.In(Data); }
    }

    void Send(int port, byte value)
    {
        Wait(InputFull, false);
        _ports.Out(port, value);
    }

    void Wait(int flag, bool set)
    {
        var watch = Stopwatch.StartNew();
        while (((_ports.In(Command) & flag) != 0) != set)
        {
            if (watch.Elapsed > _timeout) throw new TimeoutException();
            System.Threading.Thread.SpinWait(100);
        }
    }

    public void Dispose() { _ports.Dispose(); }
}

// A notebook model whose fan registers were measured on the machine.
sealed class EcProfile
{
    public string Id;           // stable: it is in the fan's key and in the restore file
    public string Product;      // /sys/class/dmi/id/product_name, exactly
    public int Target, Actual;  // registers: the speed asked for and the speed now
    public int Slowest, Fastest, Release; // values of Target; Release hands the fan back to the firmware
    public double CriticalTemp; // the CPU at or past it: full speed, whatever the curve says

    // The register's value for a duty. It looks like a period (smaller = faster), so equal steps of duty are equal steps
    // of 1/value; this also never cools less than a straight line between the two ends would.
    public int ValueFor(double percent)
    {
        double p = Math.Max(0, Math.Min(100, percent)) / 100;
        return (int)Math.Round(1 / (1.0 / Slowest + p * (1.0 / Fastest - 1.0 / Slowest)));
    }

    public static readonly EcProfile[] All = {
        // Measured on BIOS N75 01.58 (docs/specs/31-notebooks-linux.md). The firmware itself uses 54 to 164.
        new EcProfile { Id = "hp-elitebook-840-g3", Product = "HP EliteBook 840 G3",
            Target = 0x2F, Actual = 0x2E, Slowest = 164, Fastest = 40, Release = 255, CriticalTemp = 85 },
    };

    public static string ProductName(string root) { return HwmonFiles.ReadText(Path.Combine(root, "sys", "class", "dmi", "id", "product_name")); }

    public static EcProfile For(string root)
    {
        string product = ProductName(root);
        return All.FirstOrDefault(p => p.Product == product);
    }

    // Hands the fan back (true). When the EC refuses, full speed is the safe way to leave it (false: the release is
    // still owed). Throws when it refuses that too: the speed is then unknown.
    public bool HandBack(IEc ec)
    {
        try { ec.Write(Target, Release); return true; }
        catch (IOException)
        {
            ec.Write(Target, Fastest);
            return false;
        }
    }

    // nbfc-linux drives the same registers: the two would fight over the fan.
    public static bool NbfcRunning(string root)
    {
        string proc = Path.Combine(root, "proc");
        if (!Directory.Exists(proc)) return false;
        return Directory.GetDirectories(proc).Any(d => HwmonFiles.ReadText(Path.Combine(d, "comm")) == "nbfc_service");
    }
}

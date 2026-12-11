// Where a header's speed goes: a LibreHardwareMonitor control or a hwmon pwmN, or a notebook's EC
// (UniwillFanOutput).
interface IFanOutput
{
    // Sets the duty (0..100%) and returns what the hardware will really do, which may be coarser.
    double Set(double percent);
    // Hands the fan back to the BIOS / the EC's own control.
    void Default();
    // The fan's speed now; 0 when it has no tachometer.
    float Rpm();
}

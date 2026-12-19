// Zhaid Browser - Motor adaptativo: perfiles automáticos según hardware y carga
using System.Runtime.InteropServices;

namespace ZhaidBrowser;

public enum PerfProfile
{
    Emergencia = 0,
    UltraLigero = 1,
    Ahorro = 2,
    Equilibrado = 3,
    Rendimiento = 4,
    AltoRendimiento = 5
}

public sealed record ProfilePolicy(int MaxActiveTabs, TimeSpan SuspendAfter, bool LowMemoryInBackground);

public sealed class SystemSnapshot
{
    public double CpuPercent;
    public double RamUsedPercent;
    public ulong TotalRam;
    public ulong AvailRam;
    public bool OnBattery;
    public int BatteryPercent;
    public bool Foreground;
    public int Pressure;
}

public sealed class AdaptiveEngine
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    private static readonly TimeSpan DownDelay = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan UpDelay = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan EmergencyExitDelay = TimeSpan.FromSeconds(60);

    private long _lastIdle, _lastKernel, _lastUser;
    private bool _hasCpu;
    private readonly Queue<double> _cpuWindow = new();
    private readonly DateTime _started = DateTime.UtcNow;
    private DateTime _lastChange = DateTime.UtcNow;
    private DateTime _downSince = DateTime.MaxValue;
    private DateTime _upSince = DateTime.MaxValue;
    private DateTime _emergencyOkSince = DateTime.MaxValue;

    public PerfProfile MaxProfile { get; }
    public PerfProfile Current { get; private set; }
    public PerfProfile? Manual { get; set; }
    public string HardwareSummary { get; }
    public SystemSnapshot Last { get; private set; } = new();

    public AdaptiveEngine()
    {
        var m = ReadMemory();
        double gb = m.ullTotalPhys / 1073741824.0;
        int threads = Environment.ProcessorCount;

        MaxProfile =
            gb < 6 || threads <= 2 ? PerfProfile.Ahorro :
            gb < 12 || threads <= 4 ? PerfProfile.Equilibrado :
            gb < 28 || threads < 12 ? PerfProfile.Rendimiento :
            PerfProfile.AltoRendimiento;

        Current = MaxProfile < PerfProfile.Equilibrado ? MaxProfile : PerfProfile.Equilibrado;
        HardwareSummary = $"RAM {gb:0.#} GB | {threads} hilos | {RuntimeInformation.OSArchitecture}";
    }

    /// <summary>Aplica de inmediato el perfil manual (salvo en emergencia).</summary>
    public void ApplyManualNow()
    {
        if (Manual is PerfProfile m && Current != PerfProfile.Emergencia) Current = m;
    }

    public static ProfilePolicy PolicyFor(PerfProfile p) => p switch
    {
        PerfProfile.Emergencia => new ProfilePolicy(1, TimeSpan.FromSeconds(15), true),
        PerfProfile.UltraLigero => new ProfilePolicy(1, TimeSpan.FromSeconds(30), true),
        PerfProfile.Ahorro => new ProfilePolicy(2, TimeSpan.FromSeconds(90), true),
        PerfProfile.Equilibrado => new ProfilePolicy(4, TimeSpan.FromMinutes(3), true),
        PerfProfile.Rendimiento => new ProfilePolicy(6, TimeSpan.FromMinutes(7), false),
        _ => new ProfilePolicy(10, TimeSpan.FromMinutes(15), false)
    };

    public static string Name(PerfProfile p) => p switch
    {
        PerfProfile.Emergencia => "Protección del sistema",
        PerfProfile.UltraLigero => "Ultra ligero",
        PerfProfile.Ahorro => "Ahorro",
        PerfProfile.Equilibrado => "Equilibrado",
        PerfProfile.Rendimiento => "Rendimiento",
        _ => "Alto rendimiento"
    };

    public bool Tick(bool foreground, int activeTabs)
    {
        var m = ReadMemory();
        double cpu = ReadCpu();
        _cpuWindow.Enqueue(cpu);
        while (_cpuWindow.Count > 3) _cpuWindow.Dequeue();
        double cpuAvg = _cpuWindow.Average();

        double ramUsed = m.dwMemoryLoad;
        double availPct = m.ullTotalPhys == 0 ? 100 : m.ullAvailPhys * 100.0 / m.ullTotalPhys;
        ulong criticalBytes = Math.Min(1UL << 30, (ulong)(m.ullTotalPhys * 0.08));

        var power = SystemInformation.PowerStatus;
        bool onBattery = power.PowerLineStatus == PowerLineStatus.Offline;
        int battery = (int)Math.Round(Math.Clamp(power.BatteryLifePercent, 0f, 1f) * 100);

        int score = ramUsed >= 90 ? 45 : ramUsed >= 85 ? 34 : ramUsed >= 75 ? 22 : ramUsed >= 65 ? 10 : 0;
        if (m.ullAvailPhys < (2UL << 30) && m.ullTotalPhys > (6UL << 30)) score += 10;
        score += cpuAvg >= 85 ? 30 : cpuAvg >= 70 ? 18 : cpuAvg >= 50 ? 8 : 0;
        if (onBattery) score += battery < 20 ? 15 : battery < 50 ? 8 : 3;
        if (!foreground) score += 4;
        if (activeTabs > PolicyFor(Current).MaxActiveTabs) score += 3;
        score = Math.Min(100, score);

        Last = new SystemSnapshot
        {
            CpuPercent = cpuAvg,
            RamUsedPercent = ramUsed,
            TotalRam = m.ullTotalPhys,
            AvailRam = m.ullAvailPhys,
            OnBattery = onBattery,
            BatteryPercent = battery,
            Foreground = foreground,
            Pressure = score
        };

        bool isCritical = ramUsed >= 95 || availPct < 5 || m.ullAvailPhys < criticalBytes;
        var now = DateTime.UtcNow;
        var before = Current;

        if (isCritical)
        {
            Current = PerfProfile.Emergencia;
            _emergencyOkSince = DateTime.MaxValue;
        }
        else if (Current == PerfProfile.Emergencia)
        {
            bool ok = ramUsed < 85 && availPct > 10 && cpuAvg < 75;
            if (!ok) _emergencyOkSince = DateTime.MaxValue;
            else
            {
                if (_emergencyOkSince == DateTime.MaxValue) _emergencyOkSince = now;
                if (now - _emergencyOkSince >= EmergencyExitDelay) Current = PerfProfile.UltraLigero;
            }
        }
        else if (Manual is PerfProfile manual)
        {
            Current = manual;
        }
        else
        {
            var target =
                score >= 85 ? PerfProfile.Emergencia :
                score >= 70 ? PerfProfile.UltraLigero :
                score >= 50 ? PerfProfile.Ahorro :
                score >= 30 ? PerfProfile.Equilibrado :
                score >= 15 ? PerfProfile.Rendimiento :
                PerfProfile.AltoRendimiento;
            if (target > MaxProfile) target = MaxProfile;

            if (target < Current)
            {
                _upSince = DateTime.MaxValue;
                if (_downSince == DateTime.MaxValue) _downSince = now;
                if (now - _downSince >= DownDelay)
                {
                    Current = target;
                    _downSince = DateTime.MaxValue;
                }
            }
            else if (target > Current)
            {
                _downSince = DateTime.MaxValue;
                bool stable = ramUsed < 75 && cpuAvg < 60 && !(onBattery && battery < 20);
                if (!stable || _upSince == DateTime.MaxValue) _upSince = now;
                if (now - _upSince >= UpDelay && now - _started >= UpDelay && now - _lastChange >= UpDelay)
                {
                    Current = (PerfProfile)((int)Current + 1);
                    _upSince = DateTime.MaxValue;
                }
            }
            else
            {
                _downSince = DateTime.MaxValue;
                _upSince = DateTime.MaxValue;
            }
        }

        if (Current != before)
        {
            _lastChange = now;
            return true;
        }
        return false;
    }

    private static MEMORYSTATUSEX ReadMemory()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        GlobalMemoryStatusEx(ref m);
        return m;
    }

    private double ReadCpu()
    {
        if (!GetSystemTimes(out long idle, out long kernel, out long user)) return 0;
        if (!_hasCpu)
        {
            _lastIdle = idle; _lastKernel = kernel; _lastUser = user; _hasCpu = true;
            return 0;
        }

        long dIdle = idle - _lastIdle;
        long total = (kernel - _lastKernel) + (user - _lastUser);
        _lastIdle = idle; _lastKernel = kernel; _lastUser = user;
        return total <= 0 ? 0 : Math.Clamp((total - dIdle) * 100.0 / total, 0, 100);
    }
}

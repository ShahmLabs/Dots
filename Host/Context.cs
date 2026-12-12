using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Net.NetworkInformation;

record Settings
{
    public bool Inference { get; init; } = true;
    public string Listen { get; init; } = "";
    public string[] Games { get; init; } = ["LobotomyCorp", "pathogenic", "Unharvest", "portal2", "Client-Win64-Shipping", "Wuthering Waves"];
    public string[] IgnoreFullscreen { get; init; } = [];
    public bool Proactive { get; init; } = true;
    public bool ObserveApps { get; set; }
    public int CooldownSeconds { get; init; } = 30;
    public int MinFreeMB { get; init; } = 1024;
    public int QuietFrom { get; init; } = 22;
    public int QuietUntil { get; init; } = 8;
    public int RetentionDays { get; init; } = 30;
    public string[] HealthUrls { get; init; } = ["http://127.0.0.1:4301/", "http://127.0.0.1:4302/"];
}

record Context(bool Locked, bool Gaming, bool Quiet, long FreeMB, string App, bool Online, bool BatteryLow, int Cpu, uint Idle, int Ram = 0, int Commit = 0, int Gpu = 0)
{
    public const int LoadLimit = 95;
    public bool UnderPressure(Settings cfg) =>
        FreeMB < cfg.MinFreeMB || Cpu >= LoadLimit || Ram >= LoadLimit || Commit >= LoadLimit || Gpu >= LoadLimit;

    public string Gate(Settings cfg)
    {
        if (Locked) return "Locked";
        if (BatteryLow) return "Low battery";
        if (UnderPressure(cfg))
            return Gaming ? "Gaming" : "Resource pressure";
        return "";
    }
}

class MonitorHost(Settings cfg) : IDisposable
{
    [DllImport("user32.dll")] static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr handle);
    [DllImport("wtsapi32.dll")] static extern bool WTSQuerySessionInformationW(IntPtr server, int session, int info, out IntPtr buffer, out int count);
    [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr buffer);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx([In, Out] long[] info);
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus([Out] byte[] data);
    [DllImport("user32.dll")] static extern bool GetLastInputInfo([In, Out] uint[] input);

    readonly GpuMeter gpu = new();
    readonly HashSet<string> games = cfg.Games.Select(n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n).ToHashSet(StringComparer.OrdinalIgnoreCase);
    long gameUntil, lastIdle, lastTotal, nextProcesses, nextCpu;
    int cpu, gpuLoad;
    bool running;
    public void Dispose() => gpu.Dispose();
    bool Playing(long now)
    {
        if (now < nextProcesses) return running;
        nextProcesses = now + 2000;
        running = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "RunningAppID", 0) is int appId && appId is not (0 or 431960);
        if (running || games.Count == 0) return running;
        foreach (var p in Process.GetProcesses())
            using (p)
            {
                try { if (games.Contains(p.ProcessName)) running = true; } catch (InvalidOperationException) { }
            }
        return running;
    }
    public static bool Locked()
    {
        var desktop = OpenInputDesktop(0, false, 0x100);
        if (desktop == IntPtr.Zero) return true;
        CloseDesktop(desktop);
        if (!WTSQuerySessionInformationW(IntPtr.Zero, -1, 25, out var data, out int size)) return true;
        try { return size < 20 || Marshal.ReadInt32(data) != 1 || Marshal.ReadInt32(data, 16) != 1; }
        finally { WTSFreeMemory(data); }
    }

    public Context Sample()
    {
        bool locked = Locked();
        string app = "";
        bool quiet = SHQueryUserNotificationState(out int mode) != 0 || mode != 5;
        if (!locked && (cfg.ObserveApps || cfg.Games.Length > 0 || mode is 2 or 3))
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out int pid);
            try { using var p = Process.GetProcessById(pid); app = p.ProcessName; }
            catch (Exception) { }
        }
        long now = Environment.TickCount64;
        if ((!locked && Playing(now)) || games.Contains(app) ||
            (mode is 2 or 3 && !cfg.IgnoreFullscreen.Contains(app, StringComparer.OrdinalIgnoreCase)))
            gameUntil = Environment.TickCount64 + 1000L * Math.Max(1, cfg.CooldownSeconds);
        int hour = DateTime.Now.Hour;
        quiet |= cfg.QuietFrom > cfg.QuietUntil ? hour >= cfg.QuietFrom || hour < cfg.QuietUntil :
            hour >= cfg.QuietFrom && hour < cfg.QuietUntil;
        long[] mem = [64, 0, 0, 0, 0, 0, 0, 0];
        GlobalMemoryStatusEx(mem);
        byte[] power = new byte[12];
        bool low = GetSystemPowerStatus(power) && power[0] == 0 && power[2] <= 10;
        if (now >= nextCpu && GetSystemTimes(out long idle, out long kernel, out long user))
        {
            nextCpu = now + 850;
            long total = kernel + user;
            if (lastTotal != 0 && total > lastTotal) cpu = (int)(100 * (total - lastTotal - idle + lastIdle) / (total - lastTotal));
            (lastIdle, lastTotal) = (idle, total);
            gpuLoad = gpu.Sample();
        }
        uint[] input = [8, 0];
        GetLastInputInfo(input);
        return new(locked, Environment.TickCount64 < gameUntil, quiet, mem[2] >> 20, cfg.ObserveApps ? app : "",
            NetworkInterface.GetIsNetworkAvailable(), low, cpu, (unchecked((uint)Environment.TickCount) - input[1]) / 1000,
            mem[1] > 0 ? (int)(100 * (mem[1] - mem[2]) / mem[1]) : 100, mem[3] > 0 ? (int)(100 * (mem[3] - mem[4]) / mem[3]) : 0, gpuLoad);
    }
}

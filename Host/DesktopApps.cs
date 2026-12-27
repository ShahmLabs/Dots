using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

static class DesktopApps
{
    static readonly string Programs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
    static readonly Dictionary<string, string> Paths = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Notepad"] = Path.Combine(Environment.SystemDirectory, "notepad.exe"),
        ["Calculator"] = Path.Combine(Environment.SystemDirectory, "calc.exe"),
        ["Paint"] = Path.Combine(Environment.SystemDirectory, "mspaint.exe"),
        ["Task Manager"] = Path.Combine(Environment.SystemDirectory, "Taskmgr.exe"),
        ["File Explorer"] = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
        ["Obsidian"] = Path.Combine(Programs, @"Obsidian\Obsidian.exe"),
        ["VS Code"] = Path.Combine(Programs, @"Microsoft VS Code\Code.exe"),
        ["Opera GX"] = Path.Combine(Programs, @"Opera GX\opera.exe"),
        ["MarkText"] = Path.Combine(Programs, @"marktext\marktext.exe"),
        ["OpenCode"] = Path.Combine(Programs, @"ai.opencode.desktop\OpenCode.exe"),
        ["PyCharm"] = Path.Combine(Programs, @"PyCharm\bin\pycharm64.exe"),
        ["WebStorm"] = Path.Combine(Programs, @"WebStorm\bin\webstorm64.exe"),
        ["Notepad++"] = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Notepad++\notepad++.exe")
    };
    public static string Available => string.Join(", ", Paths.Where(x => File.Exists(x.Value)).Select(x => x.Key));
    public static Change? Prepare(string app)
    {
        if (!Paths.TryGetValue(app, out var exe) || !File.Exists(exe)) return null;
        using var file = File.OpenRead(exe);
        return new("Open", app, exe, Convert.ToHexString(SHA256.HashData(file)));
    }
    public static string Launch(Change change, Func<bool> allowed)
    {
        if (Prepare(change.Name) != change || !allowed()) return "";
        using var process = Process.Start(new ProcessStartInfo(change.Content)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(change.Content)!
        });
        return process is { HasExited: false } ? $"Windows started {change.Name} (PID {process.Id})." : "";
    }

    public static async Task<string> Status(string name, CancellationToken ct)
    {
        if (!Regex.IsMatch(name, @"^[\p{L}\p{N} ._+-]{1,60}$")) return "Invalid application name.";
        var image = Paths.TryGetValue(name, out var path) ? Path.GetFileNameWithoutExtension(path) : name;
        if (image.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) image = image[..^4];
        var matches = new List<(Process p, TimeSpan cpu)>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.ProcessName.Equals(image, StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add((p, p.TotalProcessorTime)); continue;
                }
            }
            catch (Exception) { }
            p.Dispose();
        }
        try
        {
            if (matches.Count == 0) return $"No process named {image} detected.";
            await Task.Delay(500, ct);
            long ram = 0; double cpu = 0; int active = 0;
            foreach (var (p, before) in matches)
            {
                try
                {
                    p.Refresh();
                    if (p.HasExited) continue;
                    cpu += (p.TotalProcessorTime - before).TotalMilliseconds;
                    ram += p.WorkingSet64;
                    active++;
                }
                catch (Exception) { }
            }
            return $"{image}: {active} running processes, {ram >> 20} MiB combined working sets, {cpu:F0} ms CPU time over 0.5 s. This cannot confirm progress or completion of any particular task.";
        }
        finally { foreach (var (p, _) in matches) p.Dispose(); }
    }
}

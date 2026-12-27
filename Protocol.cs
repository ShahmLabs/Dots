using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

record Request(string Op, string Text = "", string Id = "", string Token = "", string Digest = "");
record Item(string Id, string Title, string Body, string Digest = "", string Detail = "", string Receipt = "", string Reaction = "", string Quote = "", string Stamp = "", string Parent = "")
{
    public string Preview
    {
        get
        {
            var line = Body.TrimStart().Split('\n', 2)[0].TrimStart('#', '>', ' ', '*', '-').Trim();
            line = System.Text.RegularExpressions.Regex.Replace(line, @"\[([^\]]+)\]\([^)]+\)", "$1").Replace("**", "").Replace("`", "");
            if (line.Length <= 65) return line;
            return line[..(char.IsHighSurrogate(line[63]) ? 63 : 64)].TrimEnd() + "…";
        }
    }
    public string Checks => Receipt switch { "Sent" => "✓", "Received" => "✓✓", "Read" => "✓✓", "Responded" => "✓✓", _ => "" };
    public string Delivery => (Checks + " " + Receipt).Trim();
    public string Meta => (Reaction + "  " + Delivery).Trim();
    public bool Mine => Title.StartsWith("You   ", StringComparison.Ordinal);
}
record State(string Status, Item[] Chat, Item[] Tasks, Item[] Approvals, Item[] Memory, Item[] Devices,
    string Notice = "", string Secret = "", bool Quiet = false,
    string Name = "Dot", string Instructions = "", string Model = "", Item[]? Scheduled = null, string Version = "", string Draft = "", bool Unchanged = false, string DiscordStatus = "", bool ObserveApps = false, bool MonitorServer = false)
{
    public bool Accepted => Notice is "" or "Remembered." or "Scheduled." || Notice.StartsWith("Review", StringComparison.Ordinal);
}

static class Wire
{
    public const string Pipe = "Dots.v1";
    public static async Task Write(Stream s, object value, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        await s.WriteAsync(bytes, ct);
        await s.WriteAsync(new byte[] { 10 }, ct);
        await s.FlushAsync(ct);
    }

    public static async Task<T> Read<T>(Stream s, int limit, CancellationToken ct)
    {
        using var data = new MemoryStream();
        byte[] buffer = new byte[4096];
        while (data.Length < limit)
        {
            int n = await s.ReadAsync(buffer, ct);
            if (n == 0) throw new EndOfStreamException();
            int end = Array.IndexOf(buffer, (byte)10, 0, n);
            data.Write(buffer, 0, end < 0 ? n : end);
            if (data.Length > limit) break;
            if (end >= 0) return JsonSerializer.Deserialize<T>(data.ToArray()) ?? throw new InvalidDataException();
        }
        throw new InvalidDataException();
    }
}

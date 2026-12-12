using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

static class DiscordChannel
{
    static readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false })
    { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 256 * 1024 };

    public static bool Configure(string path, Request request)
    {
        var ids = request.Id.Split(' ');
        if (ids.Length != 3 || ids[1] == "0" || ids.Any(id => id != "0" &&
            (!Regex.IsMatch(id, @"\A[1-9][0-9]{16,19}\z") || !ulong.TryParse(id, out _)))) return false;
        byte[] encrypted;
        try
        {
            encrypted = Convert.FromBase64String(request.Text);
            var token = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
            try
            {
                if (token.Length is < 20 or > 256 || token.Any(b => b <= 32 || b >= 127)) return false;
            }
            finally { CryptographicOperations.ZeroMemory(token); }
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException) { return false; }
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(file);
        writer.WriteLine(ids[1]);
        writer.WriteLine(Convert.ToBase64String(encrypted));
        writer.WriteLine(ids[0]);
        writer.WriteLine(ids[2]);
        return true;
    }

    public static Change? Preview(string root, string text)
    {
        string path = Path.Combine(root, "discord.key");
        if (!File.Exists(path) || Tools.Sensitive(text)) return null;
        var config = File.ReadAllLines(path);
        if (config.Length is not (2 or 4) || !Regex.IsMatch(config[0], @"^\d{17,20}$")) return null;
        var parts = text.Split(' ', 2);
        string action = parts[0];
        string payload = parts.Length == 2 ? parts[1].Trim() : "";
        if (action == "poll")
        {
            var items = payload.Split('|', StringSplitOptions.TrimEntries);
            if (items.Length is < 3 or > 11 || items[0].Length is 0 or > 300 || items.Skip(1).Any(i => i.Length is 0 or > 55)) return null;
        }
        else if (action == "react")
        {
            if (!Regex.IsMatch(payload, @"^\d{17,20} (👍|❤️|✅|🎉)$")) return null;
        }
        else if (!(action == "read" && payload == "" || action == "send" && payload.Length > 0)) return null;
        return new("Discord", config[0], text, Store.Hash(config[1]));
    }

    public static async Task<string> Run(string root, Change c, string id, CancellationToken ct)
    {
        if (Preview(root, c.Content) != c) throw new InvalidDataException();
        var config = File.ReadAllLines(Path.Combine(root, "discord.key"));
        if (config[0] != c.Name || Store.Hash(config[1]) != c.Before) throw new InvalidDataException();
        var token = ProtectedData.Unprotect(Convert.FromBase64String(config[1]), null, DataProtectionScope.CurrentUser);
        using var client = new HttpRequestMessage();
        client.Headers.Authorization = new("Bot", Encoding.UTF8.GetString(token));
        CryptographicOperations.ZeroMemory(token);
        client.Headers.UserAgent.ParseAdd("DotsLocal/0.1");
        var parts = c.Content.Split(' ', 2);
        string payload = parts.Length == 2 ? parts[1].Trim() : "";
        string url = $"https://discord.com/api/v10/channels/{c.Name}/messages";
        if (parts[0] == "read") url += "?limit=5";
        else if (parts[0] == "react")
        {
            var target = payload.Split(' ');
            url += $"/{target[0]}/reactions/{Uri.EscapeDataString(target[1])}/@me";
            client.Method = HttpMethod.Put;
        }
        else
        {
            client.Method = HttpMethod.Post;
            var body = new Dictionary<string, object> { { "nonce", id }, { "enforce_nonce", true }, { "allowed_mentions", new { parse = Array.Empty<string>() } } };
            if (parts[0] == "poll")
            {
                var items = payload.Split('|', StringSplitOptions.TrimEntries);
                body["poll"] = new { question = new { text = items[0] }, answers = items.Skip(1).Select(text => new { poll_media = new { text } }), duration = 24, allow_multiselect = false };
            }
            else body["content"] = payload;
            client.Content = JsonContent.Create(body);
        }
        client.RequestUri = new Uri(url);
        using var response = await http.SendAsync(client, ct);
        response.EnsureSuccessStatusCode();
        if (parts[0] == "react" && (int)response.StatusCode == 204) return "Discord acknowledged the reaction.";
        var data = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        if (parts[0] == "read")
        {
            var rows = data.EnumerateArray().Take(5).Select(m =>
            {
                var value = m.GetProperty("content").GetString() ?? "";
                return Tools.Sensitive(value) ? "[Hidden]" : $"{m.GetProperty("id").GetString()} · {value[..Math.Min(value.Length, 450)]}";
            });
            return "Recent Discord messages\n" + string.Join("\n", rows);
        }
        if (data.GetProperty("channel_id").GetString() != c.Name || (parts[0] == "send" && data.GetProperty("content").GetString() != payload) ||
            (parts[0] == "poll" && data.GetProperty("poll").GetProperty("question").GetProperty("text").GetString() != payload.Split('|')[0].Trim()))
            throw new InvalidDataException();
        return "Discord confirmed message " + data.GetProperty("id").GetString() + ".";
    }
}

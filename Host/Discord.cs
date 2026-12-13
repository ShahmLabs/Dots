using Discord;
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

    internal record Target(string Action, ulong Guild, ulong Channel, ulong Message, string Value)
    {
        public bool OwnPost => Action is "edit" or "delete" or "pin" or "unpin" or "endpoll";
    }

    internal static Target? ParseTarget(string text)
    {
        var parts = text.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !DiscordReads.IsWrite(parts[0]) || parts[0] is "send" or "poll" || parts[0] != parts[0].ToLowerInvariant()) return null;
        var link = Regex.Match(parts[1], @"\A(?:https://discord\.com/channels/([1-9]\d{16,19})/([1-9]\d{16,19})/)?([1-9]\d{16,19})\z");
        ulong guild = 0, channel = DiscordBot.AgentChannel;
        if (!link.Success || !ulong.TryParse(link.Groups[3].Value, out var message)) return null;
        if (link.Groups[1].Success && (!ulong.TryParse(link.Groups[1].Value, out guild) || !ulong.TryParse(link.Groups[2].Value, out channel))) return null;
        if (parts[0] != "reply" && channel != DiscordBot.AgentChannel) return null;
        var value = parts.Length == 3 ? parts[2].Trim() : "";
        if (parts[0] is "reply" or "edit")
        {
            if (value.Length is 0 or > 1400 || Tools.Sensitive(value)) return null;
        }
        else if (parts[0] is "react" or "unreact")
        {
            if (!Emoji.TryParse(value, out _)) return null;
        }
        else if (value != "") return null;
        return new(parts[0], guild, channel, message, value);
    }

    internal static bool Confirmed(Target target, IMessage? message)
    {
        if (target.Action == "delete") return message == null;
        if (message is not IUserMessage post || post.Channel.Id != DiscordBot.AgentChannel || post.Id != target.Message) return false;
        return target.Action switch
        {
            "edit" => post.Content == target.Value,
            "pin" => post.IsPinned,
            "unpin" => !post.IsPinned,
            "endpoll" => post.Poll?.Results?.IsFinalized == true,
            "react" or "unreact" => post.Reactions.Any(r => r.Key.Name == target.Value && r.Value.IsMe) == (target.Action == "react"),
            _ => false
        };
    }

    internal static bool IsPost(string command) =>
        command.StartsWith("/discord send ") || command.StartsWith("/discord reply ") || command.StartsWith("/discord poll ");

    internal static bool RequestedPost(string question, string command) =>
        IsPost(command) && Regex.IsMatch(question, @"(?i)^(?:(?:can|could|would) you )?(?:please )?(?:send|post|publish|reply|share|announce|(?:create|start|make) (?:a )?poll)\b") &&
        Regex.IsMatch(question, @"(?i)\bdiscord\b|#agent\b");

    public static Change? Preview(string root, string text)
    {
        string path = Path.Combine(root, "discord.key");
        if (!File.Exists(path) || DiscordReads.Sensitive(text)) return null;
        var config = File.ReadAllLines(path);
        if (config.Length is not (2 or 4) || config[0] != DiscordBot.AgentChannel.ToString()) return null;
        var parts = text.Split(' ', 2);
        string action = parts[0];
        string payload = parts.Length == 2 ? parts[1].Trim() : "";
        if (action == "poll")
        {
            var items = payload.Split('|', StringSplitOptions.TrimEntries);
            if (items.Length is < 3 or > 11 || items[0].Length is 0 or > 300 || items.Skip(1).Any(i => i.Length is 0 or > 55)) return null;
        }
        else if (ParseTarget(text) is { } target)
        {
            if (config.Length != 4 ||
                target.Guild != 0 && config[2] != "0" && config[2] != target.Guild.ToString()) return null;
        }
        else if (!(DiscordReads.Command("/discord " + text) != null || action == "send" && payload.Length > 0)) return null;
        return new("Discord", config[0], text, Store.Hash(config[1]));
    }

    public static async Task<string> Run(string root, Change c, string id, CancellationToken ct)
    {
        if (c.Content.Split(' ', 2)[0] is not ("send" or "poll")) throw new InvalidOperationException();
        if (c.Name != DiscordBot.AgentChannel.ToString() || Preview(root, c.Content) != c) throw new InvalidDataException();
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
        client.Method = HttpMethod.Post;
        var body = new Dictionary<string, object> { { "nonce", id }, { "enforce_nonce", true }, { "allowed_mentions", new { parse = Array.Empty<string>() } } };
        if (parts[0] == "poll")
        {
            var items = payload.Split('|', StringSplitOptions.TrimEntries);
            body["poll"] = new { question = new { text = items[0] }, answers = items.Skip(1).Select(text => new { poll_media = new { text } }), duration = 24, allow_multiselect = false };
        }
        else body["content"] = payload;
        client.Content = JsonContent.Create(body);
        client.RequestUri = new Uri(url);
        using var response = await http.SendAsync(client, ct);
        response.EnsureSuccessStatusCode();
        var data = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        if (data.GetProperty("channel_id").GetString() != c.Name || (parts[0] == "send" && data.GetProperty("content").GetString() != payload) ||
            (parts[0] == "poll" && data.GetProperty("poll").GetProperty("question").GetProperty("text").GetString() != payload.Split('|')[0].Trim()))
            throw new InvalidDataException();
        return "Discord confirmed message " + data.GetProperty("id").GetString() + ".";
    }
}

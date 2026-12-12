using Discord;
using Discord.WebSocket;
using System.Text.RegularExpressions;

static class DiscordReads
{
    public static string? Command(string text)
    {
        if (Regex.IsMatch(text, @"^/discord (alerts|channels|read|search .{1,100}|read #[\w-]+)$")) return text[9..];
        if (text.StartsWith('/') || text.Contains('\n') || !Regex.IsMatch(text, @"(?i)\bdiscord\b") ||
            Regex.IsMatch(text, @"(?i)\b(send|post|delete|edit|react|poll|schedule|monitor|watch|remind|save|then)\b")) return null;
        var query = Regex.Match(text, @"(?i)\bsearch discord for (.{1,100})");
        if (query.Success) return "search " + query.Groups[1].Value.Trim('?', '"', ' ');
        var channel = Regex.Match(text, @"(?i)\b(?:read|check|show)\b.*?#([\w-]+)");
        if (channel.Success) return "read #" + channel.Groups[1].Value;
        if (Regex.IsMatch(text, @"(?i)\b(alerts?|incidents?|outages?|errors?|failures?|problems?)\b")) return "alerts";
        if (Regex.IsMatch(text, @"(?i)\b(list|show|which|what)\b.*\bchannels\b")) return "channels";
        return Regex.IsMatch(text, @"(?i)\b(recent|latest|messages|unread)\b") ? "read" : null;
    }

    public static async Task<string> Read(SocketGuild guild, ulong self, string command, CancellationToken ct, bool linksOnly)
    {
        var rooms = guild.TextChannels.Concat(guild.ThreadChannels)
            .DistinctBy(r => r.Id).Where(r => {
                var p = guild.CurrentUser.GetPermissions(r);
                return p.ViewChannel && p.ReadMessageHistory;
            }).ToArray();
        if (command.StartsWith("read #")) rooms = rooms.Where(r => r.Name.Equals(command[6..], StringComparison.OrdinalIgnoreCase)).ToArray();
        if (rooms.Length == 0) return "I couldn’t find a matching channel with readable history. Can you check my channel access?";
        if (command == "channels" && linksOnly) return $"I can read {rooms.Length} channels and threads. Use `/dots channels` to see the list privately.";
        if (command == "channels") return $"**I can read {rooms.Length} channels and threads**\n\n" +
            string.Join("\n", rooms.Select(r => $"- [#{r.Name}](https://discord.com/channels/{guild.Id}/{r.Id})"));
        bool alerts = command == "alerts";
        var term = command.StartsWith("search ") ? command[7..] : "";
        var hits = new List<(DateTimeOffset time, string line)>();
        int count = 0;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(45));
        await Parallel.ForEachAsync(rooms, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct }, async (room, _) =>
        {
            if (limit.IsCancellationRequested) return;
            try
            {
                var messages = await room.GetMessagesAsync(50, options: new RequestOptions { CancelToken = limit.Token }).FlattenAsync();
                var rows = new List<(DateTimeOffset, string)>();
                foreach (var m in messages)
                {
                    if (m.Author.Id == self) continue;
                    string body = DiscordBot.Body(m);
                    if (Tools.Sensitive(body) || string.IsNullOrWhiteSpace(body) ||
                        alerts && !DiscordBot.Incident(body) || !body.Contains(term, StringComparison.OrdinalIgnoreCase)) continue;
                    if (alerts && body.StartsWith("Kuma |", StringComparison.OrdinalIgnoreCase))
                        body = body.Split('\n')[0] + " · " + body.Split('\n').Last().Replace("Error: ", "");
                    string excerpt = Regex.Replace(Regex.Replace(body, @"<[@#][!&]?\d+>|\b\d{17,20}\b|[*\x60_\[\]<>|]", " "), @"\s+", " ").Trim();
                    if (excerpt.Length == 0) continue;
                    if (excerpt.Length > 155) excerpt = excerpt[..152] + "…";
                    if (linksOnly) rows.Add((m.Timestamp, $"[Original message](https://discord.com/channels/{guild.Id}/{room.Id}/{m.Id}) · {m.Timestamp.LocalDateTime:MMM d, h:mm tt}"));
                    else rows.Add((m.Timestamp, $"[#{room.Name}](https://discord.com/channels/{guild.Id}/{room.Id}/{m.Id}) · {m.Timestamp.LocalDateTime:MMM d, h:mm tt}\n\n{excerpt}"));
                }
                lock (hits) { count++; hits.AddRange(rows); }
            }
            catch (Exception) when (!ct.IsCancellationRequested) { }
        });
        if (count == 0) return "I couldn’t read Discord history this time. Please check my connection and channel permissions.";
        string headline = hits.Count == 0 ? (alerts ? "I didn’t find any recent alert reports." : "I didn’t find any matching messages.") :
            alerts ? $"I found {hits.Count} possible alert{(hits.Count == 1 ? "" : "s")}." : "Here’s what I found on Discord.";
        var scope = $"Checked {count} of {rooms.Length} readable channels and threads · up to 50 recent messages each.";
        if (count != rooms.Length) scope += $" I couldn’t finish {rooms.Length - count}.";
        if (hits.Count > 8) scope += " Showing the latest 8.";
        return $"## {headline}\n\n{scope}" + string.Concat(hits.OrderByDescending(x => x.time).Take(8).Select(x => "\n\n---\n\n" + x.line)) +
            (alerts && hits.Count > 0 ? "\n\nSome may already be resolved. Want me to check a specific service?" : "");
    }
}

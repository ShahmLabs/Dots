using Discord;
using Discord.WebSocket;
using System.Text.RegularExpressions;

static class DiscordReads
{
    const string Link = @"https://(?:(?:ptb|canary)\.)?discord\.com/channels/(\d{17,20})/(\d{17,20})(?:/(\d{17,20}))?\b";
    const string Room = @"<#(\d{17,20})>|(?<!\w)#([\w-]+)";
    internal static bool Latest(string text) => Regex.IsMatch(text,
        @"(?i)\b(?:last|latest|newest|most recent)\s+(?:message|msg|post|notification)\b");
    public static bool Sensitive(string text) => Tools.Sensitive(Regex.Replace(text, Link, " "));
    internal static bool IsWrite(string verb) => verb.ToLowerInvariant() is
        "send" or "react" or "unreact" or "poll" or "reply" or "edit" or "delete" or "pin" or "unpin" or "endpoll";

    internal static string? FollowUp(string question, string messageUrl, string? botAnswer)
    {
        var match = Regex.Match(question, @"(?i)^(?:can you |please )?(?:(?:show|check|read|explain|give)(?: me)? )?(?:any |the )?" +
            @"(context|replies|reactions|poll results|details|more details|what happened)(?: (?:on|for|around|to|about))?" +
            @"(?: (?:this|that|it|the))?(?: (?:result|message|alert|one))?(?: ([0-9]{1,3}|first|second|third|last)(?: one| result| message| alert)?)?[?.! ]*$");
        if (!match.Success) return question;
        var urls = botAnswer == null ? [] : Regex.Matches(botAnswer, @"(?m)^Refrence: (" + Link + @")\r?$")
            .Where(m => m.Groups[4].Success).Select(m => m.Groups[1].Value).ToArray();
        // A leading link points to the owner's question in another channel.
        if (urls.Length > 1 && botAnswer!.StartsWith("Refrence: ")) urls = urls[1..];
        if (urls.Length == 0) urls = [messageUrl];
        int position = match.Groups[2].Value.ToLowerInvariant() switch
        {
            "" => urls.Length == 1 ? 1 : 0,
            "first" => 1, "second" => 2, "third" => 3, "last" => urls.Length,
            var number => int.Parse(number)
        };
        if (position < 1 || position > urls.Length) return null;
        string action = match.Groups[1].Value.ToLowerInvariant() switch
        {
            "reactions" => "reactions", "replies" => "replies", "poll results" => "polls", _ => "context"
        };
        return action + " " + urls[position - 1];
    }

    public static string? Command(string text, bool inDiscord = false)
    {
        const string preview = "/discord preview ";
        if (text.StartsWith(preview, StringComparison.OrdinalIgnoreCase))
        {
            var request = text[preview.Length..].Trim();
            if (request.StartsWith('/') || request.StartsWith("preview ", StringComparison.OrdinalIgnoreCase)) return null;
            return Command(request, true) is string read ? "preview " + read : null;
        }
        bool explicitCommand = text.StartsWith("/discord ", StringComparison.OrdinalIgnoreCase);
        if (explicitCommand) text = text[9..].Trim();
        if (inDiscord) text = text.ReplaceLineEndings(" ");
        if (text.StartsWith('/') || text.Contains('\n')) return null;
        var link = Regex.Match(text, Link);
        var mentions = Regex.Matches(text, Room);
        bool targeted = link.Success || mentions.Count != 0;
        string scope = link.Success ? " #" + link.Groups[1].Value + "/" + link.Groups[2].Value :
            mentions.Count > 0 ? " #" + string.Join(",", mentions.Select(m => m.Groups[1].Value + m.Groups[2].Value).Distinct()) : "";
        if (!explicitCommand && !inDiscord && !targeted && !Regex.IsMatch(text, @"(?i)\bdiscord\b")) return null;
        if (explicitCommand && IsWrite(text.Split(' ', 2)[0])) return null;
        if (!targeted && !explicitCommand && !Regex.IsMatch(text, @"(?i)\bdiscord\b") &&
            Regex.IsMatch(text, @"(?i)\b(e-?mails?|outlook|whatsapp|my pc|computer|my files)\b")) return null;
        var search = Regex.Match(text, @"(?i)^(?:can you |please )?(?:discord )?(?:search|find) (?:discord for )?(.{1,350})$");
        if (search.Success)
        {
            if (link.Groups[3].Success || link.Success && (mentions.Count != 0 || link.NextMatch().Success)) return null;
            var term = Regex.Replace(Regex.Replace(search.Groups[1].Value, Link, ""), Room, "").Trim('?', '"', ' ');
            term = Regex.Replace(term, @"(?i)^for | in$", "").Trim();
            if (term.Length is 0 or > 300 || term.StartsWith('#')) return null;
            return "search" + scope + " " + NormalizeFilters(term);
        }
        text = Regex.Replace(text, Room, "").Trim();
        bool latest = Latest(text);
        if (Regex.IsMatch(text, @"(?i)\b(send|delete|edit|react|create|pin|unpin|schedule|monitor|watch|remind|save|ban|kick|rename|move|remove|mute|lock|archive)\b") ||
            Regex.IsMatch(text, @"(?i)\bpost\b") && !Regex.IsMatch(text, @"(?i)\b(?:last|latest|newest|most recent) post\b")) return null;
        var listPage = Regex.Match(text, @"(?i)(?<!\S)page:\S+");
        var listText = listPage.Success ? text.Remove(listPage.Index, listPage.Length).Trim() : text;
        string Paged(string command) => listPage.Success ? command + " " + listPage.Value.ToLowerInvariant() : command;
        if (!link.Groups[3].Success && Regex.IsMatch(text, @"(?i)\barchived (?:threads|(?:forum )?posts)\b"))
        {
            var before = Regex.Match(text, @"(?i)(?<!\S)before:\S+");
            return Paged("archived" + scope + (before.Success ? " " + before.Value.ToLowerInvariant() : ""));
        }
        if (targeted && !link.Groups[3].Success && Regex.IsMatch(Regex.Replace(listText, Link, "").Trim(),
            @"(?i)^(?:(?:can you |please )?(?:list|show|check)(?: me)? )?(?:active )?(?:threads|forum posts)(?: in| for)?[?.! ]*$"))
            return Paged("threads" + scope);
        if (!targeted && Regex.IsMatch(text, @"(?i)^(?:(?:check|verify) )?(?:discord )?(?:coverage|channel access|server access)[?.! ]*$")) return "coverage";
        var simple = Regex.Match(listText, @"(?i)^(?:(?:can you |please )?(?:list|show|check|what are)(?: me)? )?(?:(?:the|my|our|discord|server|all|active|upcoming) )*(channels|threads|roles|emojis?|stickers|events|forums|voice|permissions|server|help)[?!. ]*$");
        if (simple.Success && !targeted)
        {
            string action = simple.Groups[1].Value.ToLowerInvariant();
            return action is "help" or "permissions" or "server" ? action : Paged(action);
        }
        if (inDiscord && Regex.IsMatch(text, @"(?i)\b(what can you do|what (?:tools|commands|features) (?:do you have|are available)|your capabilities)\b")) return "help";
        var window = Regex.Match(text, @"(?i)\b(?:in |over |during )?(?:the )?(?:last|past) (?:an? |one |([0-9]{1,4}) )?(hours?|hrs?|minutes?|mins?)\b");
        var topic = Regex.Replace(text.Remove(window.Index, window.Length), Link, "").Trim();
        var catchup = Regex.IsMatch(topic,
            @"(?i)^(?:hey[ ,]+)?(?:dots?[ ,]+)?(?:anything new|what(?:['’]s| is) new|any (?:updates|news|new messages|recent activity)|did i miss anything|what did i miss|catch me up)" +
            @"(?: (?:on|in|across)(?: (?:discord|(?:the |this )?server))?)?(?: (?:today|yesterday|recently|lately|since (?:my |our |the )?last (?:check|update)))?[?.! ]*$");
        var summary = catchup || Regex.IsMatch(text, @"(?i)\b(summari[sz]e|summary|recap|catch me up|what happened|what did i miss|tldr)\b");
        var filter = Regex.Match(text, @"(?i)\b(pins|pinned|files|attachments|links|polls|reactions|images|photos|videos|audio|voice messages|forwards|forwarded|embeds|sticker messages)\b").Value.ToLowerInvariant();
        if (filter == "photos") filter = "images";
        if (filter == "forwarded") filter = "forwards";
        if (filter == "voice messages") filter = "voice-notes";
        if (filter == "sticker messages") filter = "sticker-messages";
        if (filter == "pinned") filter = "pins";
        if (filter == "attachments") filter = "files";
        if (link.Success && link.Groups[3].Success)
        {
            var target = string.Join("/", link.Groups.Cast<Group>().Skip(1).Select(g => g.Value));
            if (Regex.IsMatch(text, @"(?i)\breplies\b"))
            {
                var page = Regex.Match(text, @"(?i)\bpage:\d+\b");
                return "replies " + target + (page.Success ? " " + page.Value : "");
            }
            if (Regex.IsMatch(text, @"(?i)\b(context|around|surrounding)\b")) return "context " + target;
            if (filter is "reactions" or "polls") return filter + " " + target;
            return (summary ? "summarize-message " : "message ") + target;
        }
        var filters = Regex.Matches(NormalizeFilters(text), @"(?i)(?<!\S)(?:(?:from|mentions|replies|after|before|on|pinned|page):\S+|today|yesterday)\b>?")
            .Select(m => m.Value.TrimEnd('?', '.', '!')).ToArray();
        if (latest && filter == "")
        {
            string mode = summary ? "latest-summary" : "latest";
            return filters.Length == 0 ? mode + scope : "history-" + mode + scope + " " + string.Join(" ", filters);
        }
        bool alerts = Regex.IsMatch(text, @"(?i)\b(alerts?|incidents?|outages?|errors?|failures?|problems?)\b");
        if (filters.Length > 0 && (targeted || explicitCommand || summary || alerts || filter != "" || text == filters[0] ||
            Regex.IsMatch(text, @"(?i)\b(messages|posts|discord)\b")))
        {
            var mode = summary ? "summary" : filter != "" ? filter : alerts ? "alerts" : "search";
            return "history-" + mode + scope + " " + string.Join(" ", filters);
        }
        if (targeted && Regex.IsMatch(text, @"(?i)\b(permissions|access)\b")) return "permissions" + scope;
        if (filter != "") return filter + scope;
        if (window.Success && (summary || alerts))
        {
            int minutes = window.Groups[1].Success ? int.Parse(window.Groups[1].Value) : 1;
            if (window.Groups[2].Value.StartsWith("h", StringComparison.OrdinalIgnoreCase)) minutes *= 60;
            return (alerts && !summary ? "timed-alerts" : "catchup") + scope + " " + minutes;
        }
        if (catchup) return "catchup" + scope;
        if (summary) return "summary" + scope;
        if (alerts) return "alerts" + scope;
        if (targeted) return "read" + scope;
        if (explicitCommand) return text == "read" ? "read" : null;
        return Regex.IsMatch(text, @"(?i)\b(recent messages|latest messages|unread|discord messages|messages on discord|read discord)\b|^read$") ? "read" : null;
    }

    static string NormalizeFilters(string text)
    {
        text = Regex.Replace(text, @"(?i)\b(?:messages?|posts?)\s+(?:from|by)\s+(?=me\b|bots?\b|webhooks?\b|<@)", "from:");
        text = Regex.Replace(text, @"(?i)\b(?:from|by)\s+(?=me\b|bots?\b|webhooks?\b|<@)", "from:");
        text = Regex.Replace(text, @"(?i)\b(?:mentioning|mentions)\s+(?=me\b|<@)", "mentions:");
        return Regex.Replace(text, @"(?i)\b(after|before|on)\s+(?=\d{4}-\d{2}-\d{2})", "$1:");
    }

    internal static string MediaType(string? mime, string name)
    {
        var family = mime?.Split('/')[0].ToLowerInvariant();
        if (family is "audio" or "image" or "video") return family;
        return Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" or ".webp" or ".png" or ".gif" or ".avif" => "image",
            ".mov" or ".webm" or ".mp4" or ".mkv" => "video",
            ".mp3" or ".ogg" or ".m4a" or ".flac" or ".wav" or ".opus" => "audio",
            _ => "file"
        };
    }

    internal static bool IsRecap(string content) =>
        (content.StartsWith("Nothing new since ") || content.StartsWith("**Updates since ") ||
         content.Contains(" recent messages** · ") && content.Contains("Refrence: https://discord.com/channels/")) &&
        !content.Contains("Partial scan");

    internal static string? MonitorKey(string body)
    {
        var title = Regex.Match(body, @"(?im)^\s*\**Kuma\s*\|\s*(?:Down|Up)\s*\|\s*([^\r\n]+)");
        return title.Success ? title.Groups[1].Value.Trim(' ', '*', '\x60').ToUpperInvariant() : null;
    }

    internal static string Summary(int total, int incidents, int recoveries, int files, int polls)
    {
        if (total == 0) return "I found no eligible messages to summarize.";
        return $"**{total} recent message{(total == 1 ? "" : "s")}** · {incidents} possible incident reports · {recoveries} recovery notices" +
            (files > 0 ? $" · {files} attachments" : "") + (polls > 0 ? $" · {polls} polls" : "") +
            (incidents > 0 && recoveries > 0 ? "\nRecovery notices may refer to different issues." : "");
    }

    static IEnumerable<SocketTextChannel> Visible(SocketGuild guild) =>
        guild.TextChannels.Concat(guild.ThreadChannels).Concat(guild.VoiceChannels)
            .DistinctBy(r => r.Id).Where(r => guild.CurrentUser.GetPermissions(r).ViewChannel);

    internal static SocketTextChannel[] Readable(SocketGuild guild) =>
        Visible(guild).Where(r =>
        {
            var permissions = guild.CurrentUser.GetPermissions(r);
            return permissions.ReadMessageHistory && (r is not SocketVoiceChannel || permissions.Connect);
        }).ToArray();

    internal static string ListPage(string label, IEnumerable<string> rows, int page, bool linksOnly)
    {
        var entries = rows.Where(s => !Sensitive(s)).ToArray();
        var heading = $"**{label} · {entries.Length}**";
        if (linksOnly) return heading + "\nUse /dots for the private list.";
        const int size = 6;
        int pages = Math.Max(1, (entries.Length + size - 1) / size);
        if (page > pages) return heading + $"\nOnly {pages} page(s) available.";
        var items = entries.Skip((page - 1) * size).Take(size);
        return heading + string.Concat(items.Select(s => "\n• " + s)) +
            (pages > 1 ? $"\nPage {page}/{pages}" : "") + (page < pages ? $" · Add `page:{page + 1}` for more." : "");
    }

    public static async Task<string> Read(DiscordSocketClient client, SocketGuild guild, ulong self, ulong owner, string command, CancellationToken ct, bool linksOnly, ulong questionId)
    {
        var action = command.Split(' ', 2)[0];
        int listPage = 1;
        if (action is "roles" or "emoji" or "emojis" or "stickers" or "forums" or "voice" or "events" or "threads" or "channels" or "archived")
        {
            var marker = command.LastIndexOf(" page:", StringComparison.Ordinal);
            if (marker >= 0)
            {
                if (!int.TryParse(command[(marker + 6)..], out listPage) || listPage < 1) return "Use a positive page number, like page:2.";
                command = command[..marker];
            }
        }
        var parts = command.Split(' ', 3);
        var rooms = Readable(guild);
        string List(string label, IEnumerable<string> rows) => ListPage(label, rows, listPage, linksOnly);
        switch (action)
        {
            case "server": return $"**Server overview**\n{guild.MemberCount} members · {rooms.Length} readable channels and threads · {guild.Roles.Count} roles · {guild.PremiumSubscriptionCount} boosts";
            case "roles": return List("Roles", guild.Roles.OrderByDescending(r => r.Position).Select(r => r.Name));
            case "emoji": case "emojis": return List("Emoji", guild.Emotes.Select(e => e.Name));
            case "stickers": return List("Stickers", guild.Stickers.Select(e => e.Name));
            case "forums": return List("Forums", guild.ForumChannels.Where(c => guild.CurrentUser.GetPermissions(c).ViewChannel).Select(c => c.Name));
            case "voice": return List("Voice channels", guild.VoiceChannels.Where(c => guild.CurrentUser.GetPermissions(c).ViewChannel).Select(c => c.Name));
            case "events": return List("Events", (await guild.GetEventsAsync(new RequestOptions { CancelToken = ct })).OrderBy(e => e.StartTime).Select(e => $"{e.Name} · {e.StartTime.LocalDateTime:g}"));
            case "threads" when parts.Length == 1: return List("Active threads", rooms.OfType<SocketThreadChannel>().Select(r => $"[{r.Name}](https://discord.com/channels/{guild.Id}/{r.Id})"));
            case "channels": return List("Readable channels and threads", rooms.Select(r => $"[#{r.Name}](https://discord.com/channels/{guild.Id}/{r.Id})"));
            case "help": return Help;
        }
        ulong messageId = 0;
        ITextChannel[] selected = rooms;
        bool linked = action is "message" or "summarize-message" or "replies" or "context" ||
            action is "reactions" or "polls" && parts.Length > 1 && !parts[1].StartsWith('#');
        bool scoped = parts.Length > 1 && (parts[1].StartsWith('#') || linked);
        if (scoped)
        {
            var target = parts[1].TrimStart('#').Split('/');
            if (target.Length > 1 && target[0] != guild.Id.ToString()) return "That link belongs to another server.";
            if (linked && (target.Length != 3 || !ulong.TryParse(target[2], out messageId))) return "Please send a valid Discord message link.";
            string key = target.Length > 1 ? target[1] : target[0];
            if (action is "threads" or "archived")
            {
                var parents = rooms.Where(r => r is not (SocketThreadChannel or SocketVoiceChannel)).Cast<SocketGuildChannel>()
                    .Concat(guild.ForumChannels.Where(f => guild.CurrentUser.GetPermissions(f) is { ViewChannel: true, ReadMessageHistory: true }))
                    .Where(r => ulong.TryParse(key, out var id) ? r.Id == id : r.Name.Equals(key, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (parents.Length != 1 || parents[0] is not IThreadContainerChannel parent)
                    return "Use one readable text channel or forum. Try a channel mention or link.";
                var opts = new RequestOptions { CancelToken = ct };
                if (action == "threads")
                {
                    return List("Active threads", rooms.OfType<SocketThreadChannel>().Where(t => t.ParentChannel?.Id == parents[0].Id)
                        .Select(t => $"[{t.Name}](https://discord.com/channels/{guild.Id}/{t.Id})"));
                }
                DateTimeOffset? before = null;
                if (parts.Length == 3)
                {
                    if (!DateTime.TryParseExact(parts[2], "'before:'yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.AssumeLocal, out var date) || date.Year < 2015)
                        return "Use a date like before:2026-01-01.";
                    before = date.ToUniversalTime();
                    if (before <= parents[0].CreatedAt) return List("Archived threads", []);
                }
                var archived = await parent.GetPublicArchivedThreadsAsync(100, before, opts);
                IEnumerable<IThreadChannel> threads = archived;
                bool capped = archived.Count == 100;
                if (parents[0] is SocketTextChannel)
                {
                    var joined = await parent.GetJoinedPrivateArchivedThreadsAsync(100, before, opts);
                    capped |= joined.Count == 100;
                    threads = threads.Concat(joined);
                }
                var archiveList = List("Archived threads", threads.OrderByDescending(t => t.ArchiveTimestamp)
                    .Select(t => $"[{t.Name}](https://discord.com/channels/{guild.Id}/{t.Id}) · {t.ArchiveTimestamp.LocalDateTime:yyyy-MM-dd}"));
                return capped ? archiveList + "\nFor older results use before:YYYY-MM-DD." : archiveList;
            }
            var matches = new List<ITextChannel>();
            foreach (var channel in key.Split(','))
            {
                bool Match(IGuildChannel r) => ulong.TryParse(channel, out var id) ? r.Id == id : r.Name.Equals(channel, StringComparison.OrdinalIgnoreCase);
                var found = rooms.Where(Match).ToArray();
                if (found.Length > 1) return "Several channels have that name. Use a channel mention or link.";
                if (found.Length == 1) matches.Add(found[0]);
                else if (guild.ForumChannels.FirstOrDefault(Match) is { } forum)
                    matches.AddRange(rooms.OfType<SocketThreadChannel>().Where(t => t.ParentChannel?.Id == forum.Id));
                else if (ulong.TryParse(channel, out var channelId) &&
                    await client.GetChannelAsync(channelId, new RequestOptions { CancelToken = ct }) is IThreadChannel archived && archived.GuildId == guild.Id)
                    matches.Add(archived);
                else return "I couldn’t find that channel. Check View Channel and Read Message History access.";
            }
            selected = matches.DistinctBy(r => r.Id).ToArray();
        }
        if (selected.Length == 0) return "I couldn’t find a matching channel with View Channel and Read Message History access.";
        if (action == "permissions")
        {
            if (!scoped) return $"I can read {rooms.Length} channels and active threads. I only post in #agent.";
            if (selected.Length != 1 || selected[0] is not SocketTextChannel target) return "Check permissions for one active channel at a time.";
            var p = guild.CurrentUser.GetPermissions(target);
            return $"Read history ✓ · React {(p.AddReactions ? "✓" : "–")} · Manage messages {(p.ManageMessages ? "✓" : "–")} · Manage channels {(p.ManageChannel ? "✓" : "–")}. I only post in #agent.";
        }
        if (action == "archived") return "Use archived threads #channel with one text channel or forum.";
        bool latest = action is "latest" or "latest-summary" or "history-latest" or "history-latest-summary";
        if (latest && (!scoped || selected.Length != 1)) return "Which channel should I check? Mention one channel or paste its link.";
        bool summarizeOne = action is "latest-summary" or "history-latest-summary" or "summarize-message";
        var until = questionId == 0 ? DateTimeOffset.UtcNow : SnowflakeUtils.FromSnowflake(questionId);
        DateTimeOffset? since = null;
        string period = "";
        if (action is "catchup" or "timed-alerts")
        {
            if (int.TryParse(parts.Last(), out int minutes))
            {
                if (minutes is < 1 or > 1440) return "Choose between 1 minute and 24 hours, or ask for a date.";
                since = until.AddMinutes(-minutes);
            }
            else
            {
                since = until.AddHours(-1);
                if (linksOnly && guild.GetTextChannel(DiscordBot.AgentChannel) is { } agentRoom)
                {
                    var replies = await agentRoom.GetMessagesAsync(50, options: new RequestOptions { CancelToken = ct }).FlattenAsync();
                    foreach (var reply in replies.OfType<IUserMessage>().OrderByDescending(r => r.Id))
                    {
                        if (reply.Author.Id != self || reply.ReferencedMessage is not { } request || request.Author.Id != owner ||
                            request.Timestamp >= until || request.Timestamp < until.AddDays(-1) ||
                            !IsRecap(reply.Content) || Command(request.Content, true) != command) continue;
                        since = request.Timestamp;
                        break;
                    }
                }
            }
            var start = since.Value.LocalDateTime;
            period = start.Date == until.LocalDateTime.Date ? $"since {start:HH:mm}" : $"since {start:MMM d, HH:mm}";
        }
        bool indexed = action.StartsWith("history-") || action is "search" or "replies";
        string scope = "";
        var hits = new List<(DateTimeOffset time, string url, string excerpt, bool incident, bool recovery, int files, bool poll, string? monitor)>();
        void Add(IMessage m)
        {
            if (since != null && (m.Timestamp <= since || m.Timestamp > until)) return;
            if (since != null && m.Author.Id == owner && m.Channel.Id == DiscordBot.AgentChannel &&
                (!scoped || Command(m.Content, true)?.StartsWith("catchup") == true)) return;
            if (m.Id == questionId && m.Id != messageId) return;
            if (m.Author.Id == self && messageId == 0 && !indexed && !latest) return;
            var poll = (m as IUserMessage)?.Poll;
            var parts = DiscordBot.Parts(m).ToArray();
            var files = parts.SelectMany(p => p.Attachments).Where(a => !a.Ephemeral &&
                !a.Flags.HasFlag(AttachmentFlags.IsSpoiler) && !a.Filename.StartsWith("SPOILER_", StringComparison.OrdinalIgnoreCase)).ToArray();
            var embeds = parts.SelectMany(p => p.Embeds).ToArray();
            var stickers = parts.SelectMany(p => p.Stickers).ToArray();
            bool voice = parts.Any(p => p.Flags?.HasFlag(MessageFlags.VoiceMessage) == true);
            bool HasMedia(string type) => files.Any(a => MediaType(a.ContentType, a.Filename) == type);
            if (action == "images" && !HasMedia("image") && !embeds.Any(e => e.Image.HasValue) ||
                action == "videos" && !HasMedia("video") && !embeds.Any(e => e.Video.HasValue) ||
                action == "audio" && !HasMedia("audio") && !voice || action == "voice-notes" && !voice ||
                action == "embeds" && embeds.Length == 0 || action == "forwards" && parts.Length < 2 ||
                action == "sticker-messages" && stickers.Length == 0) return;
            string body = DiscordBot.Body(m);
            if (poll is { } vote)
            {
                var answers = vote.Answers.Select(answer =>
                {
                    var label = answer.PollMedia.Text ?? answer.PollMedia.Emoji?.Name;
                    var count = vote.Results?.AnswerCounts.FirstOrDefault(a => a.AnswerId == answer.AnswerId).Count;
                    return count == null ? label : $"{label} ({count})";
                });
                body = $"Poll · {vote.Question.Text} · {string.Join(", ", answers)} " + body;
            }
            if (files.Length > 0) body = (voice ? "Voice message" : "Files") + " · " + string.Join(", ", files.Select(a =>
                $"{a.Filename} ({a.Size:N0} bytes)" + (string.IsNullOrWhiteSpace(a.Description) ? "" : $" · {a.Description}"))) + " " + body;
            if (stickers.Length > 0) body += " Stickers · " + string.Join(", ", stickers.Select(s => s.Name));
            if (string.IsNullOrWhiteSpace(body) && embeds.Length > 0) body = "Embedded media";
            if (m.Reactions.Count > 0 && action is "reactions" or "message")
                body = "Reactions · " + string.Join(", ", m.Reactions.Select(r => $"{r.Key.Name} ×{r.Value.ReactionCount}")) + " · " + body;
            var monitor = since.HasValue ? MonitorKey(body) : null;
            bool incident = DiscordBot.Incident(body) || Regex.IsMatch(body, @"(?i)Kuma\s*\|\s*Down\b");
            bool recovery = Regex.IsMatch(body, @"(?i)\b(resolved|recovered|back online|restored|fixed|up again)\b|Kuma\s*\|\s*Up\b");
            if (monitor != null)
            {
                recovery = Regex.IsMatch(body, @"(?i)Kuma\s*\|\s*Up\b");
                incident = !recovery;
            }
            if (Sensitive(body) || string.IsNullOrWhiteSpace(body) ||
                action == "timed-alerts" && !incident && !recovery ||
                action == "alerts" && !incident || action == "files" && files.Length == 0 ||
                action == "links" && !Regex.IsMatch(body, @"https?://") || action == "polls" && poll == null ||
                action == "reactions" && m.Reactions.Count == 0) return;
            string excerpt = Regex.Replace(Regex.Replace(body, @"<[@#][!&]?\d+>|\b\d{17,20}\b|[*\x60_\[\]<>|]", " "), @"\s+", " ").Trim();
            if (excerpt.Length == 0) return;
            if (linksOnly && files.Length > 0 && action is not ("reactions" or "polls"))
            {
                var kinds = files.GroupBy(a => MediaType(a.ContentType, a.Filename));
                excerpt = string.Join(", ", kinds.Select(g => $"{g.Count()} {g.Key}")) + " · " + excerpt;
            }
            if (linksOnly && action == "reactions") excerpt = $"{m.Reactions.Sum(r => r.Value.ReactionCount)} reactions";
            if (linksOnly && action == "polls" && poll is { } current)
                excerpt = current.Results is { } results ? $"{results.AnswerCounts.Sum(a => (long)a.Count)} votes · {(results.IsFinalized ? "final" : "in progress")}" : "Poll · results unavailable";
            if (linksOnly && summarizeOne && UpdateSummary(excerpt) is string update) excerpt = update;
            else if (linksOnly && action is not ("reactions" or "polls")) excerpt = PublicDetail(excerpt, incident, recovery);
            if (since.HasValue && linksOnly && excerpt == "Message") excerpt = "New conversation";
            if (!linksOnly && !summarizeOne)
            {
                var source = Regex.Replace($"{m.Author.Username} · #{m.Channel.Name}", @"[\r\n\x60<>@*\[\]]", "");
                if (!Tools.Sensitive(source)) excerpt = source + " · " + excerpt;
            }
            int max = latest || summarizeOne || action == "message" ? 1400 : 180;
            if (excerpt.Length > max) excerpt = excerpt[..max] + "…";
            lock (hits) hits.Add((m.Timestamp, $"https://discord.com/channels/{guild.Id}/{m.Channel.Id}/{m.Id}", excerpt, incident, recovery, files.Length, poll != null, monitor == null ? null : $"{m.Channel.Id}/{monitor}"));
        }
        int count = 0, limitedRooms = 0;
        var verified = new HashSet<ulong>();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(40));
        if (indexed)
        {
            var term = action == "replies" ? $"reply:{messageId} {parts.ElementAtOrDefault(2)}" : scoped ? parts[2] : command[(action.Length + 1)..];
            if (action.StartsWith("history-")) action = action[8..];
            var query = DiscordSearch.Parse(term, owner, latest ? 1 : action is "search" or "replies" or "reactions" or "pins" ? 5 : 25, out int page);
            if (query == null) return "Check the search filters. Use a user mention, a valid page and dates like before:2026-12-01.";
            if (scoped) query.ChannelIds = selected.Select(c => c.Id).ToArray();
            if (action == "pins") query.IsPinned = true;
            GuildMessageSearchData data;
            try { data = await DiscordSearch.Fetch(guild, query, limit.Token); }
            catch (Discord.Net.HttpException) { return "Discord couldn’t run that search. Check my history access and search filters."; }
            if (data.IndexNotYetAvailable) return "Discord is still indexing this server. Try that search again shortly.";
            int unavailable = 0;
            foreach (var message in data.Messages)
            {
                if (scoped && !selected.Any(r => r.Id == message.Channel.Id)) continue;
                if (action != "reactions") { Add(message); continue; }
                // Indexed hits omit reaction counts. Fetch only the five candidates on this page.
                try
                {
                    var full = await message.Channel.GetMessageAsync(message.Id, options: new RequestOptions { CancelToken = limit.Token });
                    if (full != null) Add(full);
                    else unavailable++;
                }
                catch (Discord.Net.HttpException) { unavailable++; }
            }
            scope = $" Page {page} · {data.Messages.Count} indexed results checked.";
            if (unavailable != 0) scope += $" {unavailable} unavailable for reaction lookup.";
            if (query.Offset.Value + query.Limit.Value <= 9975 && data.TotalResults > query.Offset.Value + query.Limit.Value) scope += $" Use page:{page + 1} for more.";
            if (data.DoingDeepHistoricalIndex) scope += " Discord is still indexing older messages.";
        }
        else
        {
            await Parallel.ForEachAsync(selected, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct }, async (room, _) =>
            {
                if (limit.IsCancellationRequested) return;
                try
                {
                    var options = new RequestOptions { CancelToken = limit.Token };
                    IEnumerable<IMessage> messages;
                    if (action == "coverage")
                    {
                        await room.GetMessagesAsync(1, options: options).FlattenAsync();
                        lock (verified) verified.Add(room.Id);
                        return;
                    }
                    if (latest)
                        messages = questionId == 0
                            ? await room.GetMessagesAsync(1, options: options).FlattenAsync()
                            : await room.GetMessagesAsync(questionId, Direction.Before, 1, options: options).FlattenAsync();
                    else if (action == "context")
                        messages = await room.GetMessagesAsync(messageId, Direction.Around, 5, options: options).FlattenAsync();
                    else if (messageId != 0)
                    {
                        var message = await room.GetMessageAsync(messageId, options: options);
                        messages = message == null ? [] : [message];
                    }
                    else if (action == "pins") messages = await room.GetPinnedMessagesAsync(options);
                    else if (since.HasValue)
                    {
                        var batch = (await room.GetMessagesAsync(100, options: options).FlattenAsync()).ToArray();
                        if (batch.Length == 100 && batch.Min(m => m.Timestamp) > since.Value) Interlocked.Increment(ref limitedRooms);
                        messages = batch;
                    }
                    else messages = await room.GetMessagesAsync(50, options: options).FlattenAsync();
                    foreach (var message in messages) Add(message);
                    Interlocked.Increment(ref count);
                }
                catch (Exception) when (!ct.IsCancellationRequested) { }
            });
            if (action == "coverage")
            {
                var visible = Visible(guild).ToArray();
                var agent = guild.GetTextChannel(DiscordBot.AgentChannel);
                bool post = agent != null && guild.CurrentUser.GetPermissions(agent).SendMessages;
                var report = $"History requests succeeded in {verified.Count}/{visible.Length} visible channels and active threads. " +
                    (post ? "Send Messages is enabled in #agent." : "I need Send Messages in #agent.");
                if (!linksOnly)
                    foreach (var room in visible.Where(r => !verified.Contains(r.Id)).Take(10))
                    {
                        var p = guild.CurrentUser.GetPermissions(room);
                        var reason = !p.ReadMessageHistory ? "missing Read Message History" :
                            room is SocketVoiceChannel && !p.Connect ? "missing Connect for voice chat" : "history request failed";
                        report += $"\n• [#{room.Name}](https://discord.com/channels/{guild.Id}/{room.Id}) · {reason}";
                    }
                return report;
            }
            if (count == 0) return "I couldn’t read Discord history this time. Please check my connection and channel permissions.";
            scope = scoped && selected.Length == 1 ? "" : $" Checked {count}/{selected.Length} channels and threads.";
        }
        if (action is "catchup" or "timed-alerts")
        {
            scope = count == selected.Length && limitedRooms == 0 ? "" :
                $"\nPartial scan · {count}/{selected.Length} channels checked" + (limitedRooms > 0 ? $" · {limitedRooms} limited to 100 messages" : "");
            if (hits.Count == 0) return (action == "timed-alerts" ? $"No alerts {period}." : $"Nothing new {period}.") + scope;
        }
        if (latest || summarizeOne)
        {
            if (hits.Count == 0) return "I couldn’t read that message. It may be missing, private or filtered.";
            var item = hits.MaxBy(x => x.time);
            var answer = item.excerpt;
            if (summarizeOne && !linksOnly)
            {
                var brief = UpdateSummary(answer) ?? await Tools.Explain("Summarize this one Discord message in a short sentence.", answer, "", _ => { }, _ => { }, ct);
                if (brief != "") answer = brief;
            }
            if (linksOnly && answer == "Message") answer = "Use `/dots` for a private summary of this message.";
            return $"{answer}\n{item.time.LocalDateTime:MMM d, HH:mm}\nRefrence: {item.url}";
        }
        if (hits.Count == 0 && linked && !indexed)
            return action switch
            {
                "reactions" => "I couldn’t find visible reactions on that message.",
                "polls" => "I couldn’t find a visible poll on that message.",
                _ => "I couldn’t verify the original message. It may have been removed or hidden."
            };
        if (hits.Count == 0) return (action == "alerts" ? "I didn’t find any recent alert reports." : "I didn’t find any matching messages I could show.") + scope;
        var recent = hits.OrderByDescending(x => x.time).ToArray();
        string headline = action == "summary" ? Summary(hits.Count, hits.Count(x => x.incident), hits.Count(x => x.recovery), hits.Sum(x => x.files), hits.Count(x => x.poll)) :
            action == "alerts" ? $"I found {hits.Count} possible alert reports." : $"Found {hits.Count} matching message{(hits.Count == 1 ? "" : "s")}.";
        var shown = recent.Take(action is "summary" or "alerts" ? 3 : 6);
        if (action is "catchup" or "timed-alerts")
        {
            headline = $"**Updates {period}**";
            // Pick the newest state of each monitor before prioritizing incidents.
            var updates = recent.DistinctBy(x => x.monitor ?? x.excerpt)
                .OrderByDescending(x => x.incident || x.recovery).ToArray();
            shown = updates.Take(3);
            if (updates.Length > 3) headline += $" · 3 of {updates.Length} topics";
        }
        if (action == "summary")
        {
            var important = recent.Where(x => x.incident || x.recovery)
                .DistinctBy(x => linksOnly ? x.excerpt : PublicDetail(x.excerpt, x.incident, x.recovery)).Take(3);
            shown = important.Concat(recent).DistinctBy(x => x.url).Take(3);
            if (linksOnly)
            {
                var groups = recent.GroupBy(x => x.excerpt).OrderByDescending(g => g.Any(x => x.incident || x.recovery))
                    .ThenByDescending(g => g.Count()).ToArray();
                shown = groups.Take(3).Select(g => g.First());
                if (groups.All(g => g.Key.StartsWith("Windows event ")))
                    headline = $"**{recent.Length} Windows reports** · {groups.Length} distinct event groups";
                if (groups.Length > 3) headline += "\nShowing three groups, prioritizing alerts and recoveries.";
            }
            else
            {
                string evidence = string.Join("\n", recent.Take(18).Select(x => $"{x.time.LocalDateTime:g} {x.excerpt}"));
                var summary = await Tools.Explain("Summarize recent Discord activity and any unresolved issues. Do not assume an incident is still active.", evidence, "", _ => { }, _ => { }, ct);
                if (summary != "") headline = summary + "\n" + headline;
            }
        }
        if (action == "context")
        {
            if (!recent.Any(x => x.url.EndsWith("/" + messageId, StringComparison.Ordinal)))
                return "I couldn’t verify the original message. It may have been removed or hidden.";
            shown = recent.OrderBy(x => x.time);
        }
        string result = headline + scope;
        int number = 0;
        foreach (var x in shown)
        {
            int repeats = linksOnly && action == "summary" ? recent.Count(y => y.excerpt == x.excerpt) : 1;
            string label = repeats > 1 ? $"{repeats} messages · latest " : "";
            var prefix = linksOnly ? $"**{++number}.** " : "";
            if (action == "context" && x.url.EndsWith("/" + messageId, StringComparison.Ordinal)) prefix += "**Original** · ";
            var stamp = since.HasValue && x.time.LocalDateTime.Date == until.LocalDateTime.Date
                ? x.time.LocalDateTime.ToString("HH:mm") : x.time.LocalDateTime.ToString("MMM d, HH:mm");
            string row = $"\n\n{prefix}{x.excerpt}\n{label}{stamp}\nRefrence: {x.url}";
            if (result.Length + row.Length > 1850) break;
            result += row;
        }
        return result;
    }

    internal static string? UpdateSummary(string text)
    {
        var update = Regex.Match(text, @"(?i)\bDocker Updates? Available\s+([a-z0-9][a-z0-9.-]{0,62})\s+·\s+Image update\b");
        return update.Success ? $"WUD reported a Docker image update for `{update.Groups[1].Value}`." : null;
    }

    internal static string PublicDetail(string body, bool incident, bool recovery)
    {
        if (!recovery && Regex.IsMatch(body, @"(?i)\bWindows\b|\bEvent ID\b.*\bLevel\b"))
        {
            var ids = Regex.Matches(body, @"(?i)\bevent\s+id\W{1,12}(\d{1,5})\b")
                .Select(m => m.Groups[1].Value).Distinct().Take(3).ToArray();
            if (ids.Length > 0)
            {
                var source = Regex.Match(body, @"(?i)\bsource\W{1,12}(\.NET Runtime|Application Error|Windows Error Reporting|Application Hang|Kernel-Power|Service Control Manager|Disk|WHEA-Logger)\b").Groups[1].Value;
                var severity = Regex.Match(body, @"(?i)\blevel\W{1,12}(Error|Warning|Information|Critical)\b").Groups[1].Value;
                var critical = Regex.Match(body, @"(?i)\bcritical events\W{1,12}(\d{1,6})\b").Groups[1].Value;
                var label = "Windows event " + string.Join(", ", ids);
                if (source != "") label += " · " + source;
                if (severity != "") label += " · " + severity;
                if (critical != "") label += critical == "0" ? " · No critical events reported" : " · Critical events reported";
                return label;
            }
        }
        var topic = string.Join(" / ", Regex.Matches(body, @"(?i)\b(Windows|Kuma|Ollama|AWAC|Docker|CPU|GPU|RAM|disk|backup|database|network|API|deployment|update|Outlook|WhatsApp|Discord|DNS|latency|storage|memory|timeout|crash|exception|restart|payment|meeting|release|maintenance|image|video|audio|voice message|files|stickers|forwarded message|embedded media)\b")
            .Select(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase).Take(3));
        var code = Regex.Match(body, @"(?i)\b(?:HTTP|status code)\s*[:=]?\s*([45]\d\d)\b").Groups[1].Value;
        return (topic == "" ? "" : topic + " · ") + (recovery ? "Recovery notice" : incident ? "Possible incident" : "Message") +
            (code == "" ? "" : " · HTTP " + code);
    }

    public const string Help = """
        **Discord reads**
        • anything new? · what did I miss in the last 2 hours?
        • summarize #channel, alerts #channel, read #channel
        • search #channel words, pins, files, links, polls, reactions
        • images, videos, audio, voice messages, embeds, forwards, sticker messages
        • search from:me after:2026-01-01 page:2
        • messages from @someone, mentions:me, replies to a message link
        • summarize #channel yesterday, before:YYYY-MM-DD, on:YYYY-MM-DD
        • channels, threads #channel, archived posts #forum, forums, voice, permissions #channel
        • server, coverage, roles, events, emojis, stickers
        • channels page:2, archived threads #channel before:2026-01-01
        • Paste a message link or ask for context around it.
        • Reply with next page, context for result 2, reactions or replies.

        **Post directly in #agent**
        • !dots reply <message link> <text> or !dots send <text>
        • !dots poll Question|Yes|No

        **Review other changes in Dots**
        • !dots react <id> <emoji> or unreact
        • For my posts use !dots edit <id> <text>, delete, pin, unpin or endpoll.

        Use /dots for a private one-time question or status. Public answers stay in #agent. History checks cover up to 50 messages per readable channel or active thread.
        """;
}

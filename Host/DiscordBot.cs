using Discord;
using Discord.WebSocket;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

record DiscordConversation(string Scope, string Quote, Func<string, CancellationToken, Task<Item[]>> Lookup);

static class DiscordBot
{
    public const ulong AgentChannel = 123456789012345678;
    public static bool Addressed(ulong source, bool mentioned, bool replying) =>
        source == AgentChannel || mentioned || replying;

    public static string PublicReply(ulong guild, ulong source, ulong message, string text) =>
        source == AgentChannel ? text : $"Refrence: https://discord.com/channels/{guild}/{source}/{message}\n{text}";

    internal static string Contextualize(string text, ulong channel)
    {
        if (text.Contains('#') || text.Contains("discord.com/channels/")) return text;
        var scoped = Regex.Replace(text, @"(?i)\b(?:this (?:channel|thread|chat)|in here)\b", $"<#{channel}>");
        return scoped == text && DiscordReads.Latest(text) && DiscordReads.Command(text, true) != null ? $"{text} <#{channel}>" : scoped;
    }

    public static bool Accept(ulong owner, ulong guild, ulong author, ulong sourceGuild, bool bot)
        => !bot && owner != 0 && guild != 0 && owner == author && guild == sourceGuild;

    static readonly Regex Problem = new(@"\b(outage|unreachable|unavailable|offline|crash(?:ed|ing)?|broken|failed|failing|failure|critical|timed? out|timeout|not working|(?:server|service|site|app|api|website|bot|database) (?:is )?down|(?:http |error )50[0234]|50[0234] error)\b|متعطل|مش شغال|عطل|توقف عن العمل", RegexOptions.IgnoreCase);
    static readonly Regex RoutineText = new(@"(?i)\bcritical event monitor\b|\b(?:critical(?: events)?|failures?|errors?|failed|timeouts?)\W{1,12}0\b|\b(?:no|zero|0)\s+(?:critical events|critical(?! events\b)|failed|failures?|errors?|timeouts?)\b(?!\W{1,12}[1-9])");
    static readonly Regex AppFailure = new(@"(?i)\b(?:unhandled (?:[\w.]+ )?exception|application error|application crash|(?:event )?level\W{1,12}error)\b");
    internal static IEnumerable<string> VisibleText(IMessageComponent component)
    {
        switch (component)
        {
            case TextDisplayComponent text: yield return text.Content; break;
            case ContainerComponent { IsSpoiler: not true } box:
                foreach (var line in box.Components.SelectMany(VisibleText)) yield return line;
                break;
            case SectionComponent section:
                foreach (var line in section.Components.SelectMany(VisibleText)) yield return line;
                if (section.Accessory is ThumbnailComponent { IsSpoiler: not true } image)
                    yield return image.Description;
                break;
            case MediaGalleryComponent gallery:
                foreach (var item in gallery.Items.Where(i => !i.IsSpoiler))
                    yield return item.Description ?? "Media attachment";
                break;
            case FileComponent { IsSpoiler: not true } file: yield return file.Name; break;
        }
    }

    internal static IEnumerable<IMessage> Parts(IMessage message)
    {
        yield return message;
        if (message is IUserMessage { ForwardedMessages: { } forwarded })
            foreach (var snapshot in forwarded)
                if (snapshot.Message != null) yield return snapshot.Message;
    }

    internal static string Body(IMessage message)
    {
        var lines = new List<string?>();
        foreach (var part in Parts(message))
        {
            if (part != message) lines.Add("Forwarded message");
            lines.Add(part.Content);
            foreach (var embed in part.Embeds)
            {
                lines.AddRange([embed.Author?.Name, embed.Title, embed.Description]);
                lines.AddRange(embed.Fields.Select(f => $"{f.Name}: {f.Value}"));
                lines.Add(embed.Footer?.Text);
            }
            lines.AddRange(part.Components.SelectMany(VisibleText));
        }
        return string.Join("\n", lines.Where(s => !string.IsNullOrWhiteSpace(s))).Trim();
    }

    internal static (string? Monitor, bool Incident, bool Recovery) Classify(string body)
    {
        if (body.Length is 0 or > 4000 || Tools.Sensitive(body) || Regex.IsMatch(body, @"(?i)\b(false alarm|test alert)\b"))
            return default;

        // Recovery cards also contain the original "Went Offline" timestamp and sometimes the previous error.
        var kuma = Regex.Match(body, @"(?im)^[ \t*✅❌]*Kuma\s*\|\s*(?<state>Down|Up|Recovery|Recovered|Success|Warning)\s*\|\s*(?<name>[^\r\n]+)");
        if (!kuma.Success)
            kuma = Regex.Match(body, @"(?im)^[ \t*✅❌]*Your service (?<name>[^\r\n]+?) (?:is (?:back )?|went )(?<state>up|down)[.! ✅❌*\r]*$");
        if (kuma.Success)
        {
            var state = kuma.Groups["state"].Value.ToLowerInvariant();
            return (kuma.Groups["name"].Value.Trim(' ', '*', '\x60'), state == "down", state is "up" or "recovery" or "recovered");
        }

        var status = Regex.Match(body, @"(?im)(?:\||^[ \t*]*(?:status|result|outcome)\s*:)[ \t*\x60]*(success(?:ful)?|up|healthy|recovery|recovered|resolved|down|failure|failed|error)[ \t*\x60\r]*$");
        if (status.Success)
        {
            var state = status.Groups[1].Value.ToLowerInvariant();
            return (null, state is "down" or "failure" or "failed" or "error", state is "up" or "recovery" or "recovered" or "resolved");
        }

        bool recovery = Regex.IsMatch(body, @"(?i)\b(resolved|fixed|recovered|back online|no longer|restored|up again)\b");
        bool problem = Problem.IsMatch(RoutineText.Replace(body, "")) || AppFailure.IsMatch(body);
        return (null, problem && !recovery, recovery);
    }

    public static bool Incident(string body) => Classify(body).Incident;

    public static string Draft(string body)
    {
        var alert = Classify(body);
        if (!alert.Incident) return "";
        if (alert.Monitor is string monitor)
        {
            var name = Regex.IsMatch(monitor, @"\A[\p{L}\p{N} _|()+.-]{1,100}\z") ? " **" + monitor + "**" : " a monitor";
            var error = Regex.Match(body, @"(?im)^Error:[ \t]*([^\r\n]+)").Groups[1].Value;
            var code = Regex.Match(error, @"(?i)\b(?:HTTP|status code|error)\W{1,8}([45]\d\d)\b");
            var reason = code.Success ? " (HTTP " + code.Groups[1].Value + ")" :
                Regex.IsMatch(error, @"(?i)\b(?:timeout|timed out|ETIMEDOUT)\b") ? " (request timed out)" :
                Regex.IsMatch(error, @"(?i)\b(?:ECONNREFUSED|connection refused)\b") ? " (connection refused)" :
                Regex.IsMatch(error, @"(?i)\b(?:ENOTFOUND|EAI_AGAIN)\b") ? " (DNS lookup failed)" :
                Regex.IsMatch(error, @"(?i)\bno heartbeat\b") ? " (missed heartbeat)" : "";
            return $"Kuma marked{name} down{reason}.";
        }

        var detail = DiscordReads.PublicDetail(body, true, false);
        if (detail.Contains(" · HTTP ")) return detail + ".";
        if (detail.StartsWith("Windows event "))
            return detail + (Regex.IsMatch(body, @"(?i)\b(unhandled|application error|application crash)\b") ? ". Did the application restart successfully?" : ".");
        var symptom = Problem.Match(RoutineText.Replace(body, "")).Value;
        return Regex.IsMatch(body, @"[\u0600-\u06FF]") ? "هل المشكلة ما زالت مستمرة؟ أي خدمة تأثرت ومتى بدأت؟" :
        AppFailure.IsMatch(body) ? "Did the application restart successfully, or is the same error still happening?" :
        Regex.IsMatch(body, @"(?i)\b(timed? out|timeout)\b") ?
        "Is the request timing out every time or only occasionally? Which service and approximate time should we check?" :
        Regex.IsMatch(body, @"(?i)\b(backup|backups)\b") ?
        "When was the last successful backup? Is this affecting one job or all of them?" :
        Regex.IsMatch(body, @"(?i)\b(deploy|deployment|build|pipeline)\b") ?
        "Which stage failed, and is the previous version still working?" :
        Regex.IsMatch(body, @"(?i)\b(login|sign.in|logging in)\b") ?
        "Is this affecting everyone or only one account? Please keep sign-in codes and account details private." :
        Regex.IsMatch(body, @"(?i)\b(crash|crashed|crashing|broken|not working)\b") ?
        "Is this still happening? What were you trying to do just before it stopped working?" :
        symptom == "" ? detail + "." : detail.Replace("Possible incident", "Reported issue · " + symptom) + ".";
    }

    public static async Task Listen(Agent agent, string[] config, CancellationToken ct, bool monitor)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Connect(agent, config, ct, monitor);
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is HttpRequestException or IOException or System.Net.Sockets.SocketException
                or System.Net.WebSockets.WebSocketException or TimeoutException or OperationCanceledException)
            {
                agent.ReportDiscord(ct, "Connection failed · retrying in 30s");
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
            }
            catch (Exception) { agent.ReportDiscord(ct, "Check bot setup"); return; }
        }
    }

    static async Task Connect(Agent agent, string[] config, CancellationToken ct, bool monitor)
    {
        if (!ulong.TryParse(config[0], out var channel) || !ulong.TryParse(config[2], out var guildId) ||
           !ulong.TryParse(config[3], out var owner)) { agent.ReportDiscord(ct, "Check bot setup"); return; }
        if (channel != AgentChannel) { agent.ReportDiscord(ct, "Connect the #agent channel"); return; }
        while (!agent.Allowed) await Task.Delay(5000, ct);
        ct.ThrowIfCancellationRequested();
        agent.ReportDiscord(ct, "Connecting");
        using var client = new DiscordSocketClient(new DiscordSocketConfig
        {
            GatewayIntents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent,
            MessageCacheSize = 0,
            AlwaysDownloadUsers = false
        });
        bool registered = false;
        client.Ready += () =>
        {
            _ = Register();
            return Task.CompletedTask;
        };
        async Task Register()
        {
            try
            {
                var guild = client.Guilds.FirstOrDefault(g => (guildId == 0 || g.Id == guildId) && g.GetTextChannel(channel) != null);
                if (guild == null) { agent.ReportDiscord(ct, "Install the bot and check channel access"); return; }
                guildId = guild.Id;
                while (!agent.Allowed) await Task.Delay(5000, ct);
                if (!registered && !ct.IsCancellationRequested)
                {
                    if (owner == 0)
                    {
                        var app = await client.GetApplicationInfoAsync();
                        if (app.Team != null || app.Owner == null)
                        {
                            agent.ReportDiscord(ct, "Enter your user ID for a team bot");
                            return;
                        }
                        owner = app.Owner.Id;
                    }
                    var commands = await guild.GetApplicationCommandsAsync();
                    while (!agent.Allowed) await Task.Delay(5000, ct);
                    ct.ThrowIfCancellationRequested();
                    if (!commands.Any(c => c.Name == "dots"))
                        await guild.CreateApplicationCommandAsync(new SlashCommandBuilder().WithName("dots")
                            .WithDescription("Ask your local assistant privately")
                            .AddOption("message", ApplicationCommandOptionType.String, "Question", isRequired: true).Build());
                    registered = true;
                }
                agent.RegisterReader(ct, (command, cancel, linksOnly, questionId) => DiscordReads.Read(client, guild, client.CurrentUser.Id, owner, command, cancel, linksOnly, questionId));
                var readable = DiscordReads.Readable(guild).Length;
                agent.ReportDiscord(ct, (monitor ? "Connected · monitoring server" : "Connected") + $" · {readable} readable channels and threads");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception) { agent.ReportDiscord(ct, "Check bot permissions"); }
        }
        client.JoinedGuild += guild => { if (guild.GetTextChannel(channel) != null) _ = Register(); return Task.CompletedTask; };
        client.Disconnected += _ => { agent.ReportDiscord(ct, "Disconnected"); return Task.CompletedTask; };
        async Task<IUserMessage> Post(ulong source, ulong message, string text, CancellationToken cancel)
        {
            if (!registered || ct.IsCancellationRequested || !agent.Allowed ||
                client.GetChannel(AgentChannel) is not SocketTextChannel room || room.Guild.Id != guildId)
                throw new InvalidOperationException();
            var content = PublicReply(guildId, source, message, text);
            var sent = await room.SendMessageAsync(content, options: new RequestOptions { CancelToken = cancel },
                allowedMentions: AllowedMentions.None, flags: MessageFlags.SuppressEmbeds, messageReference: source == AgentChannel ? new MessageReference(message) : null);
            if (sent.Channel.Id != AgentChannel || sent.Content != content) throw new InvalidDataException();
            return sent;
        }
        agent.RegisterReplies(ct, async (change, cancel) =>
        {
            if (change.Kind == "Discord")
            {
                var target = DiscordChannel.ParseTarget(change.Content) ?? throw new InvalidDataException();
                if (!registered || change.Name != AgentChannel.ToString() || target.Guild != 0 && target.Guild != guildId ||
                    ct.IsCancellationRequested || !agent.Allowed ||
                    await client.GetChannelAsync(target.Channel, new RequestOptions { CancelToken = cancel }) is not ITextChannel channel ||
                    channel.GuildId != guildId) throw new InvalidOperationException();
                var options = new RequestOptions { CancelToken = cancel };
                if (await channel.GetMessageAsync(target.Message, options: options) is not IUserMessage post ||
                    post.Channel.Id != target.Channel || post.Id != target.Message || ct.IsCancellationRequested || !agent.Allowed)
                    throw new InvalidOperationException();
                if (target.Action == "reply")
                {
                    var reply = await Post(channel.Id, post.Id, target.Value, cancel);
                    return $"[Replied in #agent](https://discord.com/channels/{guildId}/{AgentChannel}/{reply.Id}).";
                }
                if (channel.Id != AgentChannel || target.OwnPost && post.Author.Id != client.CurrentUser.Id)
                    throw new InvalidOperationException();
                switch (target.Action)
                {
                    case "edit":
                        await post.ModifyAsync(p => { p.Content = target.Value; p.AllowedMentions = AllowedMentions.None; }, options);
                        break;
                    case "delete": await post.DeleteAsync(options); break;
                    case "pin": await post.PinAsync(options); break;
                    case "unpin": await post.UnpinAsync(options); break;
                    case "endpoll" when post.Poll.HasValue: await post.EndPollAsync(options); break;
                    case "react": await post.AddReactionAsync(Emoji.Parse(target.Value), options); break;
                    case "unreact": await post.RemoveReactionAsync(Emoji.Parse(target.Value), client.CurrentUser.Id, options); break;
                    default: throw new InvalidDataException();
                }
                var updated = await channel.GetMessageAsync(target.Message, options: options);
                if (!DiscordChannel.Confirmed(target, updated)) throw new InvalidDataException();
                return target.Action == "delete" ? "Deleted my post in #agent." :
                    $"[Confirmed {target.Action} in #agent](https://discord.com/channels/{guildId}/{AgentChannel}/{target.Message}).";
            }
            var ids = change.Name.Split('/');
            if (!registered || ct.IsCancellationRequested || ids[0] != guildId.ToString() ||
                client.GetChannel(ulong.Parse(ids[1])) is not SocketGuildChannel source || source.Guild.Id != guildId ||
                source is not IMessageChannel room) throw new InvalidOperationException();
            var opts = new RequestOptions { CancelToken = cancel };
            var original = await room.GetMessageAsync(ulong.Parse(ids[2]), CacheMode.AllowDownload, opts);
            if (original == null || Store.Hash(Body(original)) != change.Before || ct.IsCancellationRequested || !agent.Allowed)
                throw new InvalidOperationException();
            var sent = await Post(room.Id, original.Id, change.Content, cancel);
            return $"[Posted in #agent](https://discord.com/channels/{guildId}/{AgentChannel}/{sent.Id}).";
        });
        // Public page navigation is tied to the exact bot response, never a private /dots question.
        var searches = new Dictionary<ulong, string>();
        if (monitor)
        {
            client.MessageDeleted += (message, channel) =>
            {
                agent.IncidentChanged(ct, channel.Id, message.Id, null);
                return Task.CompletedTask;
            };
            client.MessagesBulkDeleted += (messages, channel) =>
            {
                foreach (var message in messages) agent.IncidentChanged(ct, channel.Id, message.Id, null);
                return Task.CompletedTask;
            };
            client.MessageUpdated += (previous, message, channel) =>
            {
                if (registered && !ct.IsCancellationRequested && channel is SocketGuildChannel room &&
                    room.Guild.Id == guildId && agent.CheckIncidentEdit(ct, message.Id, Body(message)))
                    _ = RefreshIncident(message.Id, room.Id, channel);
                return Task.CompletedTask;
            };
        }
        async Task RefreshIncident(ulong id, ulong room, IMessageChannel channel)
        {
            try
            {
                // Gateway updates can contain only the fields that changed.
                var message = await channel.GetMessageAsync(id, options: new RequestOptions { CancelToken = ct });
                if (ct.IsCancellationRequested || message == null || message.Author.Id == client.CurrentUser.Id) return;
                var body = Body(message);
                agent.IncidentChanged(ct, room, id, body);
                if (message.Author.Id != owner || room != AgentChannel)
                    agent.FlagIncident(ct, guildId, room, id, body);
            }
            catch (OperationCanceledException) { }
            catch (Discord.Net.HttpException) { }
            catch (HttpRequestException) { }
        }
        client.MessageReceived += message =>
        {
            if (!registered || ct.IsCancellationRequested || message.Channel is not SocketGuildChannel room ||
                room.Guild.Id != guildId || message.Author.Id == client.CurrentUser.Id) return Task.CompletedTask;
            string mention = $@"<@!?{client.CurrentUser.Id}>";
            var reference = (message as SocketUserMessage)?.ReferencedMessage;
            bool replying = reference?.Author.Id == client.CurrentUser.Id;
            if (!Addressed(room.Id, Regex.IsMatch(message.Content, mention), replying) || !Accept(owner, guildId, message.Author.Id, room.Guild.Id, message.Author.IsBot))
            {
                if (!monitor) return Task.CompletedTask;
                var body = Body(message);
                agent.FlagIncident(ct, guildId, room.Id, message.Id, body);
                return Task.CompletedTask;
            }
            if (!agent.Allowed) return Task.CompletedTask;
            string question = Regex.Replace(message.Content, "^" + mention, "").Trim();
            bool action = question.StartsWith("!dots ", StringComparison.OrdinalIgnoreCase);
            if (!action) question = Contextualize(Regex.Replace(question, mention, "").Trim(), room.Id);
            if (question == "" && (message.Attachments.Count > 0 || message.Embeds.Count > 0 ||
                message is IUserMessage { ForwardedMessages.Count: > 0 }))
                question = $"https://discord.com/channels/{guildId}/{room.Id}/{message.Id}";
            bool clarify = false;
            if (!action && reference != null)
            {
                var resolved = DiscordReads.FollowUp(question, $"https://discord.com/channels/{guildId}/{room.Id}/{reference.Id}",
                    replying ? reference.Content : null);
                clarify = resolved == null;
                question = resolved ?? question;
            }
            if (!action && reference != null && !replying && Regex.IsMatch(question, @"(?i)\b(this|that|summari[sz]e|explain|check|read)\b") &&
                !question.Contains('#') && !question.Contains("discord.com/channels/"))
                question += $" https://discord.com/channels/{guildId}/{room.Id}/{reference.Id}";
            if (replying && DiscordSearch.PageRequest(question))
            {
                lock (searches)
                    if (searches.TryGetValue(reference!.Id, out var previous))
                        question = DiscordSearch.TurnPage(previous, question)!;
            }
            async Task<Item[]> Lookup(string term, CancellationToken cancel)
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                limit.CancelAfter(TimeSpan.FromSeconds(8));
                try
                {
                    IEnumerable<IMessage> rows;
                    if (term == "")
                        rows = await message.Channel.GetMessagesAsync(message.Id, Direction.Before, 20,
                            options: new RequestOptions { CancelToken = limit.Token }).FlattenAsync();
                    else
                    {
                        var search = new SearchGuildMessages
                        {
                            ChannelIds = new[] { AgentChannel }, AuthorIds = new[] { owner },
                            Content = term, MaxMessageId = message.Id, Limit = 6,
                            SortAlgorithm = SortAlgorithm.Timestamp, SortDirection = SortDirection.Descending
                        };
                        rows = (await DiscordSearch.Fetch(room.Guild, search, limit.Token)).Messages;
                    }
                    return rows.Where(m => m.Channel.Id == AgentChannel && m.Id < message.Id &&
                            (m.Author.Id == owner || term == "" && m.Author.Id == client.CurrentUser.Id) &&
                            !string.IsNullOrWhiteSpace(m.Content) && !DiscordReads.Sensitive(m.Content) &&
                            (term != "" || m.Timestamp > message.Timestamp.AddHours(-2)))
                        .OrderByDescending(m => m.Id).Take(8).Reverse()
                        .Select(m => new Item(m.Id.ToString(), m.Author.Id == owner ? "Owner" : "Dots", m.Content)).ToArray();
                }
                catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { return []; }
                catch (Exception ex) when (ex is Discord.Net.HttpException or HttpRequestException) { return []; }
            }
            string quote = reference != null && (replying || reference.Author.Id == owner) && !DiscordReads.Sensitive(reference.Content)
                ? (replying ? "Dots: " : "Owner: ") + reference.Content[..Math.Min(600, reference.Content.Length)] : "";
            var conversation = room.Id == AgentChannel ? new DiscordConversation("discord:" + Store.Hash($"{guildId}/{owner}"), quote, Lookup) : null;
            _ = Dispatch(clarify ? null : question, false, async answer =>
            {
                var sent = await Post(room.Id, message.Id, answer, ct);
                if (!answer.Contains("indexed results checked.") || DiscordReads.Command(question, true) == null) return;
                lock (searches)
                {
                    if (searches.Count >= 32) searches.Remove(searches.Keys.Min());
                    searches[sent.Id] = question;
                }
            }, message.Id, conversation);
            return Task.CompletedTask;
        };
        client.SlashCommandExecuted += async command =>
        {
            if (!registered || command.CommandName != "dots" || command.GuildId != guildId || ct.IsCancellationRequested) return;
            if (!Accept(owner, guildId, command.User.Id, command.GuildId ?? 0, command.User.IsBot))
            {
                await command.RespondAsync("This assistant is private.", ephemeral: true);
                return;
            }
            if (!agent.Allowed)
            {
                await command.RespondAsync("Dots is paused right now.", ephemeral: true);
                return;
            }
            await command.DeferAsync(ephemeral: true);
            string text = command.Data.Options.FirstOrDefault(o => o.Name == "message")?.Value as string ?? "";
            _ = Dispatch(Contextualize(text, command.Channel.Id), true, answer => command.ModifyOriginalResponseAsync(m => { m.Content = answer; m.AllowedMentions = AllowedMentions.None; }));
        };
        async Task Dispatch(string? question, bool direct, Func<string, Task> reply, ulong questionId = 0, DiscordConversation? conversation = null)
        {
            try
            {
                string? answer = question == null ? "Which result? Try `context for result 2` or paste the message link." :
                    await agent.DiscordReply(question, direct, ct, questionId, conversation, direct ? null : reply);
                if (ct.IsCancellationRequested) return;
                if (answer == null || !agent.Allowed)
                {
                    if (!direct) return;
                    answer = "Dots paused while working on this.";
                }
                await reply(answer.Length <= 1850 ? answer : answer[..1849] + "…");
            }
            catch (Exception) { agent.ReportDiscord(ct, "Reply failed"); }
        }
        ct.ThrowIfCancellationRequested();
        var bytes = ProtectedData.Unprotect(Convert.FromBase64String(config[1]), null, DataProtectionScope.CurrentUser);
        try { await client.LoginAsync(TokenType.Bot, Encoding.UTF8.GetString(bytes)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
        ct.ThrowIfCancellationRequested();
        await client.StartAsync();
        await Task.Delay(Timeout.Infinite, ct);
    }
}

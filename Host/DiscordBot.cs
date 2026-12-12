using Discord;
using Discord.WebSocket;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

static class DiscordBot
{
    public static bool Accept(ulong owner, ulong channel, ulong author, ulong source, bool bot)
        => !bot && owner != 0 && channel != 0 && owner == author && channel == source;

    public static async Task Listen(Agent agent, string[] config, CancellationToken ct)
    {
        if (!ulong.TryParse(config[0], out var channel) || !ulong.TryParse(config[2], out var guildId) ||
           !ulong.TryParse(config[3], out var owner)) { agent.ReportDiscord(ct, "Check bot setup"); return; }
        while (!agent.Allowed) await Task.Delay(5000, ct);
        using var client = new DiscordSocketClient(new DiscordSocketConfig
        {
            GatewayIntents = GatewayIntents.Guilds | GatewayIntents.GuildMessages,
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
                var guild = client.GetGuild(guildId);
                if (guild?.GetTextChannel(channel) == null) { agent.ReportDiscord(ct, "Channel unavailable"); return; }
                while (!agent.Allowed) await Task.Delay(5000, ct);
                if (!registered && !ct.IsCancellationRequested)
                {
                    var commands = await guild.GetApplicationCommandsAsync();
                    while (!agent.Allowed) await Task.Delay(5000, ct);
                    ct.ThrowIfCancellationRequested();
                    if (!commands.Any(c => c.Name == "dots"))
                        await guild.CreateApplicationCommandAsync(new SlashCommandBuilder().WithName("dots")
                            .WithDescription("Ask your local assistant privately")
                            .AddOption("message", ApplicationCommandOptionType.String, "Question", isRequired: true).Build());
                    registered = true;
                }
                agent.ReportDiscord(ct, "Connected");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception) { agent.ReportDiscord(ct, "Check bot permissions"); }
        }
        client.Disconnected += _ => { agent.ReportDiscord(ct, "Disconnected"); return Task.CompletedTask; };
        client.MessageReceived += message =>
        {
            if (!Accept(owner, channel, message.Author.Id, message.Channel.Id, message.Author.IsBot) ||
                message.Channel is not SocketGuildChannel room || room.Guild.Id != guildId || ct.IsCancellationRequested || !agent.Allowed) return Task.CompletedTask;
            string mention = $@"<@!?{client.CurrentUser.Id}>";
            if (!Regex.IsMatch(message.Content, mention)) return Task.CompletedTask;
            return Dispatch(Regex.Replace(message.Content, mention, "").Trim(), false,
                answer => message.Channel.SendMessageAsync(answer, allowedMentions: AllowedMentions.None, messageReference: new MessageReference(message.Id)));
        };
        client.SlashCommandExecuted += async command =>
        {
            if (command.CommandName != "dots" || command.GuildId != guildId || ct.IsCancellationRequested || !agent.Allowed) return;
            if (!Accept(owner, channel, command.User.Id, command.Channel.Id, command.User.IsBot))
            {
                await command.RespondAsync("This assistant is private.", ephemeral: true);
                return;
            }
            await command.DeferAsync(ephemeral: true);
            string text = command.Data.Options.FirstOrDefault(o => o.Name == "message")?.Value as string ?? "";
            await Dispatch(text, true, answer => command.ModifyOriginalResponseAsync(m => { m.Content = answer; m.AllowedMentions = AllowedMentions.None; }));
        };
        Task Dispatch(string question, bool direct, Func<string, Task> reply)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    string? answer = await agent.DiscordReply(question, direct, ct);
                    if (answer != null && !ct.IsCancellationRequested && agent.Allowed) await reply(answer.Length <= 1900 ? answer : answer[..1899] + "…");
                }
                catch (Exception) { agent.ReportDiscord(ct, "Reply failed"); }
            }, ct);
            return Task.CompletedTask;
        }
        try
        {
            ct.ThrowIfCancellationRequested();
            var bytes = ProtectedData.Unprotect(Convert.FromBase64String(config[1]), null, DataProtectionScope.CurrentUser);
            try { await client.LoginAsync(TokenType.Bot, Encoding.UTF8.GetString(bytes)); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
            ct.ThrowIfCancellationRequested();
            await client.StartAsync();
            await Task.Delay(Timeout.Infinite, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception) { agent.ReportDiscord(ct, "Check bot setup"); }
    }
}

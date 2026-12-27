using Discord;
using System.Globalization;
using System.Text.RegularExpressions;

static class DiscordSearch
{
    internal static bool PageRequest(string question) =>
        Regex.IsMatch(question, @"(?i)^(?:next(?: page)?|more|previous(?: page)?|page[: ]\d{1,4})[.!? ]*$");

    internal static string? TurnPage(string original, string question)
    {
        if (!PageRequest(question)) return null;
        var number = Regex.Match(question, @"\d+");
        const string marker = @"(?i)(?<!\S)page:(\d+)\b";
        var current = Regex.Match(original, marker);
        int page = current.Success && int.TryParse(current.Groups[1].Value, out var n) ? n : 1;
        page = number.Success ? int.Parse(number.Value) :
            page + (question.StartsWith("previous", StringComparison.OrdinalIgnoreCase) ? -1 : 1);
        return Regex.Replace(original, marker, "").TrimEnd('?', '.', '!', ' ') + $" page:{Math.Max(1, page)}";
    }

    public static SearchGuildMessages? Parse(string text, ulong owner, int pageSize, out int page)
    {
        page = 1;
        var query = new SearchGuildMessages { SortAlgorithm = SortAlgorithm.Timestamp, SortDirection = SortDirection.Descending };
        var words = new List<string>();
        var authors = new List<ulong>();
        var mentions = new List<ulong>();
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = word.Split(':', 2);
            var key = pair[0].ToLowerInvariant();
            var value = pair.Length == 2 ? pair[1].ToLowerInvariant() : "";
            if (pair.Length == 1 && key is "today" or "yesterday") { value = key; key = "on"; }
            else if (pair.Length == 1) { words.Add(word); continue; }
            switch (key)
            {
                case "page":
                    if (!int.TryParse(value, out page) || page < 1 || page > 9975 / pageSize + 1) return null;
                    break;
                case "from" when value is "bot" or "bots": query.AuthorFilterBots = true; break;
                case "from" when value is "user" or "users": query.AuthorFilterUsers = true; break;
                case "from" when value is "webhook" or "webhooks": query.AuthorFilterWebhooks = true; break;
                case "from":
                case "mentions":
                case "replies":
                    ulong id = owner;
                    if (value != "me" && (!Regex.IsMatch(value, @"^(?:<@!?\d{17,20}>|\d{17,20})$") ||
                        !ulong.TryParse(value.Trim('<', '@', '!', '>'), out id))) return null;
                    if (key == "from") authors.Add(id);
                    else if (key == "mentions") mentions.Add(id);
                    else query.RepliedToUserIds = new[] { id };
                    break;
                case "reply":
                    if (!ulong.TryParse(value, out var message) || value.Length is < 17 or > 20) return null;
                    query.RepliedToMessageIds = new[] { message };
                    break;
                case "pinned":
                    if (!bool.TryParse(value, out bool pinned)) return null;
                    query.IsPinned = pinned;
                    break;
                case "after":
                case "before":
                case "on":
                    DateTime day;
                    if (value is "today" or "yesterday") day = DateTime.Today.AddDays(value == "today" ? 0 : -1);
                    else if (!DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day)) return null;
                    if (day < new DateTime(2015, 1, 2) || day > DateTime.Today.AddDays(1)) return null;
                    if (key != "before") query.MinMessageId = SnowflakeUtils.ToSnowflake(day) - 1;
                    if (key != "after") query.MaxMessageId = SnowflakeUtils.ToSnowflake(key == "on" ? day.AddDays(1) : day);
                    break;
                default: words.Add(word); break;
            }
        }
        if (query.MinMessageId.IsSpecified && query.MaxMessageId.IsSpecified && query.MinMessageId.Value + 1 >= query.MaxMessageId.Value) return null;
        if (words.Count != 0) query.Content = string.Join(" ", words);
        if (authors.Count != 0) query.AuthorIds = authors.ToArray();
        if (mentions.Count != 0) query.UserMentionIds = mentions.ToArray();
        query.Limit = pageSize;
        query.Offset = (page - 1) * pageSize;
        return query;
    }

    public static async Task<GuildMessageSearchData> Fetch(IGuild guild, SearchGuildMessages query, CancellationToken ct)
    {
        var options = new RequestOptions { CancelToken = ct };
        var data = await guild.SearchMessagesAsync(query, CacheMode.AllowDownload, options);
        if (data.IndexNotYetAvailable && data.RetryAfter is > 0 and <= 8)
        {
            await Task.Delay(TimeSpan.FromSeconds(data.RetryAfter.Value), ct);
            data = await guild.SearchMessagesAsync(query, CacheMode.AllowDownload, options);
        }
        return data;
    }
}

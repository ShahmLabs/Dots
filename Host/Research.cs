using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

static class Research
{
    static readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false })
    { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 128 * 1024 };

    public static async Task<string> Search(string topic, CancellationToken ct)
    {
        var query = "https://en.wikipedia.org/w/api.php?action=query&list=search&srlimit=3&format=json&srsearch=" + Uri.EscapeDataString(topic);
        using var request = new HttpRequestMessage(HttpMethod.Get, query);
        request.Headers.UserAgent.ParseAdd("DotsLocal/0.1 (Windows; personal assistant)");
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        var root = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        var hits = new List<string>();
        foreach (var row in root.GetProperty("query").GetProperty("search").EnumerateArray().Take(3))
        {
            string snippet = WebUtility.HtmlDecode(Regex.Replace(row.GetProperty("snippet").GetString()!, "<[^>]*>", ""));
            var id = row.GetProperty("pageid").GetInt64();
            hits.Add($"{row.GetProperty("title").GetString()}\n{snippet}\nhttps://en.wikipedia.org/?curid={id}");
        }
        return hits.Count == 0 ? "I couldn't find a Wikipedia article for that topic." : "Wikipedia results for " + topic + "\n\n" + string.Join("\n\n", hits);
    }
}

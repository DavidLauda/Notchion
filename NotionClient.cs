using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Notchion;

internal sealed class NotionException(string message) : Exception(message);

internal sealed class NotionClient
{
    private static readonly HttpClient DefaultHttp = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(15)
    };
    private readonly HttpClient http;
    private readonly string token;

    public NotionClient(string token, HttpClient? http = null)
    {
        this.token = token;
        this.http = http ?? DefaultHttp;
    }

    public static bool TryGetDatabaseId(string input, out Guid id)
    {
        if (Guid.TryParse(input, out id))
            return true;
        if (!Uri.TryCreate(input, UriKind.Absolute, out var url) || url.Scheme != "https" ||
            !(url.Host.Equals("notion.so", StringComparison.OrdinalIgnoreCase) ||
              url.Host.EndsWith(".notion.so", StringComparison.OrdinalIgnoreCase) ||
              url.Host.Equals("notion.com", StringComparison.OrdinalIgnoreCase) ||
              url.Host.EndsWith(".notion.com", StringComparison.OrdinalIgnoreCase) ||
              url.Host.EndsWith(".notion.site", StringComparison.OrdinalIgnoreCase)))
            return false;
        string path = url.AbsolutePath.TrimEnd('/');
        return path.Length >= 36 && Guid.TryParseExact(path[^36..], "D", out id) ||
               path.Length >= 32 && Guid.TryParseExact(path[^32..], "N", out id);
    }

    public async Task<NotionDataSource[]> GetSourcesAsync(Guid databaseId, CancellationToken cancel)
    {
        using var json = await SendAsync(HttpMethod.Get, $"databases/{databaseId:D}", null, cancel);
        if (!json.RootElement.TryGetProperty("data_sources", out var sources) ||
            sources.GetArrayLength() == 0)
            throw new NotionException("Open the source database in Notion and use its link.");

        return sources.EnumerateArray().Select(source => new NotionDataSource(
            source.GetProperty("id").GetString()!,
            source.GetProperty("name").GetString() ?? "Untitled source")).ToArray();
    }

    public async Task<NotionProperty[]> GetPropertiesAsync(string sourceId, CancellationToken cancel)
    {
        using var json = await SendAsync(HttpMethod.Get, $"data_sources/{Guid.Parse(sourceId):D}", null, cancel);
        return json.RootElement.GetProperty("properties").EnumerateObject().Select(entry =>
        {
            var property = entry.Value;
            string type = property.GetProperty("type").GetString()!;
            return new NotionProperty(property.GetProperty("id").GetString()!, entry.Name, type,
                type == "status" ? ReadStatuses(property.GetProperty("status")) : []);
        }).ToArray();
    }

    private static NotionStatus[] ReadStatuses(JsonElement status)
    {
        var groups = new Dictionary<string, string>();
        foreach (var group in status.GetProperty("groups").EnumerateArray())
            foreach (var id in group.GetProperty("option_ids").EnumerateArray())
                groups[id.GetString()!] = group.GetProperty("name").GetString()!;
        return status.GetProperty("options").EnumerateArray().Select(option =>
        {
            string id = option.GetProperty("id").GetString()!;
            return new NotionStatus(id, option.GetProperty("name").GetString()!,
                groups.GetValueOrDefault(id, ""));
        }).ToArray();
    }

    public async Task<NotchTask[]> GetTasksAsync(NotionSettings settings, DateTime day, CancellationToken cancel)
    {
        string dateColumn = settings.DuePropertyId;
        // Include adjacent dates in the server query, then use the PC's local date for timed tasks.
        var filter = new
        {
            and = new object[]
            {
                new { property = dateColumn, date = new { on_or_after = IsoDay(day.AddDays(-1)) } },
                new { property = dateColumn, date = new { before = IsoDay(day.AddDays(2)) } }
            }
        };
        var tasks = new List<NotchTask>();
        string? cursor = null;
        do
        {
            var query = new Dictionary<string, object>
            {
                ["filter"] = filter,
                ["sorts"] = new[] { new { property = dateColumn, direction = "ascending" } },
                ["page_size"] = 100
            };
            if (cursor is not null)
                query["start_cursor"] = cursor;
            using var json = await SendAsync(HttpMethod.Post,
                $"data_sources/{Guid.Parse(settings.DataSourceId):D}/query", query, cancel);
            foreach (var page in json.RootElement.GetProperty("results").EnumerateArray())
            {
                if (page.GetProperty("object").GetString() == "page" && ReadTask(page, settings, day) is { } task)
                    tasks.Add(task);
            }
            bool hasMore = json.RootElement.GetProperty("has_more").GetBoolean();
            string? next = json.RootElement.GetProperty("next_cursor").GetString();
            if (hasMore && (next is null || next == cursor))
                throw new NotionException("Notion returned an incomplete task list. Try refreshing.");
            cursor = hasMore ? next : null;
        }
        while (cursor is not null);
        return tasks.ToArray();
    }

    private static NotchTask? ReadTask(JsonElement page, NotionSettings settings, DateTime day)
    {
        var properties = page.GetProperty("properties").EnumerateObject()
            .ToDictionary(property => property.Value.GetProperty("id").GetString()!, property => property.Value);
        if (!properties.TryGetValue(settings.DuePropertyId, out var due) ||
            !properties.TryGetValue(settings.TitlePropertyId, out var title) ||
            !properties.TryGetValue(settings.CompletionPropertyId, out var completion) ||
            !due.TryGetProperty("date", out var date) ||
            !title.TryGetProperty("title", out var richText) ||
            !completion.TryGetProperty(settings.CompletionType, out var value))
            throw new NotionException("The database columns changed. Open connection settings to select them again.");
        if (date.ValueKind == JsonValueKind.Null)
            return null;
        string? start = date.GetProperty("start").GetString();
        string time = "";
        if (DateOnly.TryParseExact(start, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var allDay))
        {
            if (allDay != DateOnly.FromDateTime(day))
                return null;
        }
        else if (DateTimeOffset.TryParse(start, CultureInfo.InvariantCulture, DateTimeStyles.None, out var timed) &&
                 timed.LocalDateTime.Date == day.Date)
            time = timed.LocalDateTime.ToString("t");
        else
            return null;

        string name = string.Concat(richText.EnumerateArray().Select(part => part.GetProperty("plain_text").GetString()));
        string? statusId = settings.CompletionType == "status" && value.ValueKind == JsonValueKind.Object
            ? value.GetProperty("id").GetString() : null;
        bool done = settings.CompletionType == "checkbox"
            ? value.GetBoolean() : string.Equals(statusId, settings.DoneStatusId, StringComparison.OrdinalIgnoreCase);
        return new NotchTask(string.IsNullOrWhiteSpace(name) ? "Untitled task" : name, time,
            done, page.GetProperty("id").GetString(), statusId);
    }

    public async Task UpdateCompletionAsync(NotionSettings settings, string pageId,
        bool done, string? statusId, CancellationToken cancel)
    {
        object completion = settings.CompletionType == "checkbox"
            ? new { checkbox = done }
            : new { status = new { id = statusId ?? throw new NotionException("Choose a status in connection settings.") } };
        var body = new { properties = new Dictionary<string, object> { [settings.CompletionPropertyId] = completion } };
        using var response = await SendAsync(HttpMethod.Patch, $"pages/{Guid.Parse(pageId):D}", body, cancel);
    }

    private static string IsoDay(DateTime day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private async Task<JsonDocument> SendAsync(HttpMethod method, string path, object? body, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(method, new Uri("https://api.notion.com/v1/" + path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("Notion-Version", "2026-12-01");
        if (body is not null)
            request.Content = JsonContent.Create(body);
        try
        {
            using var response = await http.SendAsync(request, cancel);
            if (!response.IsSuccessStatusCode)
                throw new NotionException(response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => "Notion rejected the token. Check it in connection settings.",
                    HttpStatusCode.Forbidden => "Check the connection’s Read content and Update content permissions.",
                    HttpStatusCode.NotFound => "Notion couldn’t find the item. Check the link and add the connection to the source database.",
                    HttpStatusCode.BadRequest => "Notion rejected the request. Check the database columns and status options.",
                    HttpStatusCode.TooManyRequests => "Notion is limiting requests. Try again in a moment.",
                    _ => "Notion couldn’t complete the request. Try again."
                });
            await using var stream = await response.Content.ReadAsStreamAsync(cancel);
            return await JsonDocument.ParseAsync(stream, cancellationToken: cancel);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new NotionException("Notion took too long to respond. Try again.");
        }
        catch (HttpRequestException)
        {
            throw new NotionException("Couldn’t reach Notion. Check your internet connection.");
        }
        catch (IOException)
        {
            throw new NotionException("The connection to Notion was interrupted. Try again.");
        }
    }
}

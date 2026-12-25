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
                groups.GetValueOrDefault(id, ""),
                option.TryGetProperty("color", out var color) ? color.GetString() ?? "default" : "default");
        }).ToArray();
    }

    public async Task<NotionStatus[]> GetStatusOptionsAsync(NotionSettings settings, CancellationToken cancel)
    {
        if (settings.CompletionType != "status")
            return [];
        var properties = await GetPropertiesAsync(settings.DataSourceId, cancel);
        return properties.FirstOrDefault(property => property.Id == settings.CompletionPropertyId &&
            property.Type == "status")?.Options
            ?? throw new NotionException("The Status column changed. Select it again in connection settings.");
    }

    public async Task<NotchTask[]> GetTasksAsync(NotionSettings settings, DateTime day, CancellationToken cancel,
        NotionStatus[]? options = null)
    {
        string dateColumn = settings.DuePropertyId;
        var today = DateOnly.FromDateTime(day);
        var selection = settings.EffectiveDateFilter;
        var filter = BuildDateFilter(dateColumn, today, selection);
        if (filter is null)
            return [];
        // The API returns only the title unless the other properties are requested explicitly.
        string fields = string.Join("&", new[]
        {
            settings.TitlePropertyId, settings.DuePropertyId, settings.CompletionPropertyId
        }.Select(id => "filter_properties=" + Uri.EscapeDataString(id)));
        string path = $"data_sources/{Guid.Parse(settings.DataSourceId):D}/query?{fields}";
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
            using var json = await SendAsync(HttpMethod.Post, path, query, cancel);
            foreach (var page in json.RootElement.GetProperty("results").EnumerateArray())
            {
                if (page.GetProperty("object").GetString() == "page" &&
                    ReadTask(page, settings, today, selection, options) is { } task)
                    tasks.Add(task);
            }
            bool hasMore = json.RootElement.GetProperty("has_more").GetBoolean();
            string? next = json.RootElement.GetProperty("next_cursor").GetString();
            if (hasMore && (next is null || next == cursor))
                throw new NotionException("Notion returned an incomplete task list. Try refreshing.");
            cursor = hasMore ? next : null;
        }
        while (cursor is not null);
        return tasks.OrderBy(task => task.IsUndated).ToArray();
    }

    private static object? BuildDateFilter(string column, DateOnly today, NotionDateFilter selection)
    {
        var categories = new List<object>();
        if (selection.Range != DueDateRange.None || selection.IncludeOverdue)
        {
            var bounds = new List<object>();
            // Widen each boundary by a day so the server cannot exclude a date near a local midnight.
            if (!selection.IncludeOverdue)
                bounds.Add(new { property = column, date = new { on_or_after = IsoDay(today.AddDays(-1)) } });
            if (selection.EndExclusive(today) is { } end)
                bounds.Add(new { property = column, date = new { before = IsoDay(end.AddDays(1)) } });
            categories.Add(bounds.Count switch
            {
                0 => new { property = column, date = new { is_not_empty = true } },
                1 => bounds[0],
                _ => new { and = bounds }
            });
        }
        if (selection.IncludeUndated)
            categories.Add(new { property = column, date = new { is_empty = true } });
        return categories.Count switch
        {
            0 => null,
            1 => categories[0],
            _ => new { or = categories }
        };
    }

    private static NotchTask? ReadTask(JsonElement page, NotionSettings settings,
        DateOnly today, NotionDateFilter selection, NotionStatus[]? options)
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
        bool usesStatus = settings.CompletionType == "status";
        string? statusId = usesStatus && value.ValueKind == JsonValueKind.Object
            ? value.GetProperty("id").GetString() : null;
        var status = options?.FirstOrDefault(option => option.Id.Equals(statusId, StringComparison.OrdinalIgnoreCase));
        bool done = usesStatus
            ? status?.IsComplete == true || (statusId is not null &&
                statusId.Equals(settings.DoneStatusId, StringComparison.OrdinalIgnoreCase))
            : value.GetBoolean();
        bool undated = date.ValueKind == JsonValueKind.Null;
        if (undated && (!selection.IncludeUndated || done))
            return null;

        string time = "No due date";
        DateOnly? localDay = null;
        if (!undated)
        {
            string? start = date.GetProperty("start").GetString();
            bool allDay = DateOnly.TryParseExact(start, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var dueDay);
            string clock = "";
            if (!allDay)
            {
                if (!DateTimeOffset.TryParse(start, CultureInfo.InvariantCulture, DateTimeStyles.None, out var timed))
                    return null;
                dueDay = DateOnly.FromDateTime(timed.LocalDateTime);
                clock = timed.LocalDateTime.ToString("t");
            }
            localDay = dueDay;
            if (dueDay < today)
            {
                if (!selection.IncludeOverdue || done)
                    return null;
                time = "Overdue · " + dueDay.ToString("MMM d");
            }
            else
            {
                if (selection.EndExclusive(today) is { } end && dueDay >= end)
                    return null;
                time = dueDay == today ? clock :
                    dueDay.ToString("MMM d") + (allDay ? "" : " · " + clock);
            }
        }
        string name = string.Concat(richText.EnumerateArray().Select(part => part.GetProperty("plain_text").GetString()));
        string? statusName = usesStatus ? status?.Name ?? StatusText(value, "name") ?? "Set status" : null;
        string statusColor = status?.DisplayColor ?? StatusText(value, "color") ?? (done ? "green" : "gray");
        return new NotchTask(string.IsNullOrWhiteSpace(name) ? "Untitled task" : name, time,
            done, page.GetProperty("id").GetString(), statusId, undated)
        {
            DueDay = localDay,
            DueStart = undated ? null : date.GetProperty("start").GetString(),
            DueEnd = !undated && date.TryGetProperty("end", out var endValue) ? endValue.GetString() : null,
            StatusName = statusName,
            StatusColor = statusColor
        };
    }

    private static string? StatusText(JsonElement status, string field) =>
        status.ValueKind == JsonValueKind.Object && status.TryGetProperty(field, out var property)
            ? property.GetString() : null;

    public async Task UpdateCompletionAsync(NotionSettings settings, string pageId,
        bool done, string? statusId, CancellationToken cancel)
    {
        object completion = settings.CompletionType == "checkbox"
            ? new { checkbox = done }
            : new { status = new { id = statusId ?? throw new NotionException("Choose a status in connection settings.") } };
        var body = new { properties = new Dictionary<string, object> { [settings.CompletionPropertyId] = completion } };
        using var response = await SendAsync(HttpMethod.Patch, $"pages/{Guid.Parse(pageId):D}", body, cancel);
    }

    public async Task<string> CreateTaskAsync(NotionSettings settings, string title, DateOnly? due,
        string? statusId, CancellationToken cancel)
    {
        var properties = new Dictionary<string, object>
        {
            [settings.TitlePropertyId] = new { title = new[] { new { type = "text", text = new { content = title } } } }
        };
        if (due is { } date)
            properties[settings.DuePropertyId] = new { date = new { start = IsoDay(date) } };
        if (settings.CompletionType == "status" && statusId is not null)
            properties[settings.CompletionPropertyId] = new { status = new { id = statusId } };
        var body = new
        {
            parent = new { type = "data_source_id", data_source_id = Guid.Parse(settings.DataSourceId).ToString("D") },
            properties
        };
        using var response = await SendAsync(HttpMethod.Post, "pages", body, cancel);
        return response.RootElement.GetProperty("id").GetString()
            ?? throw new NotionException("Notion didn’t return the new task’s ID. Check the database before trying again.");
    }

    public async Task UpdateTaskAsync(NotionSettings settings, NotchTask task, string title, DateOnly? due,
        string? statusId, CancellationToken cancel)
    {
        var changes = new Dictionary<string, object>();
        if (title != task.Title)
            changes[settings.TitlePropertyId] = new { title = new[] { new { type = "text", text = new { content = title } } } };
        if (statusId != null && statusId != task.StatusId && settings.CompletionType == "status")
            changes[settings.CompletionPropertyId] = new { status = new { id = statusId } };
        if (due != task.DueDay)
        {
            // Shift both ends of an existing range without discarding its time of day.
            string Shift(string original, int days) => original.Length == 10
                ? IsoDay(DateOnly.ParseExact(original, "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(days))
                : DateTimeOffset.Parse(original, CultureInfo.InvariantCulture).LocalDateTime.AddDays(days)
                    .ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
            int delta = (due?.DayNumber ?? 0) - (task.DueDay?.DayNumber ?? 0);
            changes[settings.DuePropertyId] = due == null ? new { date = (object?)null } :
                new { date = new {
                    start = task.DueStart == null ? IsoDay(due.Value) : Shift(task.DueStart, delta),
                    end = task.DueEnd == null ? null : Shift(task.DueEnd, delta)
                } };
        }
        if (changes.Count == 0) return;
        using var response = await SendAsync(HttpMethod.Patch, $"pages/{Guid.Parse(task.PageId!):D}",
            new { properties = changes }, cancel);
    }

    public async Task CreateNoteAsync(string sourceId, string text, CancellationToken cancel)
    {
        var columns = await GetPropertiesAsync(sourceId, cancel);
        var title = columns.Single(p => p.Type == "title");
        var date = columns.FirstOrDefault(p => p.Type == "date" && p.Name == "Date");
        string[] parts = text.Trim().ReplaceLineEndings("\n").Split('\n', 2);
        if (parts[0].Length > 2000) throw new NotionException("Keep the first line under 2,001 characters.");
        var properties = new Dictionary<string, object> {
            [title.Id] = new { title = new[] { new { type = "text", text = new { content = parts[0].Trim() } } } }
        };
        if (date != null) properties[date.Id] = new { date = new { start = IsoDay(DateOnly.FromDateTime(DateTime.Today)) } };
        var children = new List<object>();
        if (parts.Length > 1)
        {
            var body = parts[1].Trim();
            while (body.Length != 0)
            {
                int count = Math.Min(body.Length, 2000);
                if (char.IsHighSurrogate(body[count - 1])) count--;
                if (count == 0) throw new NotionException("Check the last character in the note.");
                children.Add(new { @object = "block", type = "paragraph", paragraph = new {
                    rich_text = new[] { new { type = "text", text = new { content = body[..count] } } }
                } });
                body = body[count..];
            }
        }
        using var response = await SendAsync(HttpMethod.Post, "pages", new {
            parent = new { type = "data_source_id", data_source_id = Guid.Parse(sourceId).ToString("D") },
            properties, children
        }, cancel);
        if (!response.RootElement.TryGetProperty("id", out _))
            throw new NotionException("Check Notes in Notion before saving again.");
    }

    private static string IsoDay(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private async Task<JsonDocument> SendAsync(HttpMethod method, string path, object? body, CancellationToken cancel)
    {
        bool creatingTask = method == HttpMethod.Post && path == "pages";
        const string uncertainCreate = "Couldn’t confirm the new page. Check the database before trying again.";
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
                    HttpStatusCode.Forbidden when creatingTask =>
                        "Enable Insert content for Notchion in the Notion Developer Portal, then try again.",
                    HttpStatusCode.Forbidden => "Check the connection’s Read content and Update content permissions.",
                    HttpStatusCode.NotFound => "Notion couldn’t find the item. Check the link and add the connection to the source database.",
                    HttpStatusCode.BadRequest => "Notion rejected the request. Check the database columns and status options.",
                    HttpStatusCode.TooManyRequests => "Notion is limiting requests. Try again in a moment.",
                    _ when creatingTask && (int)response.StatusCode >= 500 => uncertainCreate,
                    _ => "Notion couldn’t complete the request. Try again."
                });
            await using var stream = await response.Content.ReadAsStreamAsync(cancel);
            return await JsonDocument.ParseAsync(stream, cancellationToken: cancel);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new NotionException(creatingTask ? uncertainCreate : "Notion took too long to respond. Try again.");
        }
        catch (HttpRequestException)
        {
            throw new NotionException(creatingTask ? uncertainCreate : "Couldn’t reach Notion. Check your internet connection.");
        }
        catch (IOException)
        {
            throw new NotionException(creatingTask ? uncertainCreate : "The connection to Notion was interrupted. Try again.");
        }
    }
}

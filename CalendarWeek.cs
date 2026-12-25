using System.Globalization;
using System.IO;
using System.Text.Json;

namespace Notchion;

internal sealed record CalendarSource(string AccountId, string CalendarId, string Name, string Provider,
    string Color, bool CanWrite, bool IsPrimary)
{
    public string Key => AccountId + "/" + CalendarId;
    public string Label => $"{Provider} · {Name}";
}

internal sealed record CalendarEntry(CalendarSource Source, string Title, DateTime Start, DateTime End, bool AllDay)
{
    public string? EventId { get; init; }
    public bool Recurring { get; init; }
    public bool Meeting { get; init; }
    public bool Editable => Source.CanWrite && !string.IsNullOrWhiteSpace(EventId);
    public bool On(DateTime day) => Start < day.Date.AddDays(1) && (End > day.Date || Start.Date == day.Date);
    public string TimeOn(DateTime day)
    {
        if (AllDay) return "All day";
        if (Start < day.Date && End >= day.Date.AddDays(1)) return "Ongoing";
        if (Start < day.Date) return "Until " + End.ToString("HH:mm");
        return Start.ToString("HH:mm") + (End.Date == day.Date && End > Start ? " – " + End.ToString("HH:mm") : "");
    }
}

internal sealed record CalendarWeek(DateTime Monday, CalendarSource[] Sources, CalendarEntry[] Entries, bool Partial)
{
    public CalendarEntry? Upcoming(DateTime now, HashSet<string> hidden)
    {
        // Ignore all-day dates and long course blocks that would take over the notch.
        var candidates = Entries.Where(item => !item.AllDay && !hidden.Contains(item.Source.Key) &&
            item.End > now && item.End - item.Start < TimeSpan.FromDays(1) &&
            item.Start <= now.AddHours(1)).ToArray();
        var next = candidates.Where(e => e.Start > now).MinBy(e => e.Start);
        if (next != null && next.Start <= now.AddMinutes(10)) return next;
        return candidates.Where(e => e.Start <= now).MaxBy(e => e.Start) ?? next;
    }

    public static DateTime StartOf(DateTime day) => day.Date.AddDays(-((int)day.DayOfWeek + 6) % 7);

    public static CalendarWeek Read(JsonElement data, DateTime monday)
    {
        string[] colors = ["#A7CBF0", "#93CEA9", "#D1B5E9", "#F2BB91", "#E9B1CC", "#E8CE89", "#91D2CE", "#F0B0AA", "#C2BFB6"];
        var sources = new List<CalendarSource>();
        var entries = new List<CalendarEntry>();
        bool partial = data.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0;
        foreach (var account in data.GetProperty("accounts").EnumerateArray())
        {
            string provider = account.GetProperty("providerName").GetString() ?? "Calendar";
            provider = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(provider);
            bool writable = account.TryGetProperty("capabilities", out var capabilities) &&
                capabilities.TryGetProperty("writeEvents", out var permission) && permission.ValueKind == JsonValueKind.True;
            foreach (var calendar in account.GetProperty("calendars").EnumerateArray())
            {
                var source = new CalendarSource(account.GetProperty("accountId").GetString()!,
                    calendar.GetProperty("calendarId").GetString()!, calendar.GetProperty("name").GetString() ?? provider,
                    provider, colors[sources.Count % colors.Length],
                    writable && calendar.TryGetProperty("isReadOnly", out var readOnly) && readOnly.ValueKind == JsonValueKind.False,
                    calendar.TryGetProperty("isPrimary", out var primary) && primary.ValueKind == JsonValueKind.True);
                sources.Add(source);
                if (!calendar.TryGetProperty("events", out var events)) continue;
                foreach (var item in events.EnumerateArray())
                {
                    if (item.TryGetProperty("eventStatus", out var status) && status.GetString() is "cancelled" or "canceled")
                        continue;
                    if (!item.TryGetProperty("period", out var period) || !TryDate(period, "start", out var start, out bool allDay))
                    {
                        partial = true;
                        continue;
                    }
                    if (!TryDate(period, "end", out var end, out _)) end = allDay ? start.AddDays(1) : start;
                    string? title = item.TryGetProperty("summary", out var summary) ? summary.GetString() : null;
                    entries.Add(new(source, string.IsNullOrWhiteSpace(title) ? "Busy" : title, start, end, allDay)
                    {
                        EventId = item.TryGetProperty("eventId", out var id) ? id.GetString() : null,
                        Meeting = item.TryGetProperty("isMeeting", out var meeting) && meeting.ValueKind == JsonValueKind.True,
                        Recurring = item.TryGetProperty("isRecurring", out var recurring) && recurring.ValueKind == JsonValueKind.True
                    });
                }
            }
        }
        return new(monday, sources.ToArray(), entries.OrderByDescending(e => e.AllDay).ThenBy(e => e.Start).ToArray(), partial);
    }

    private static bool TryDate(JsonElement period, string field, out DateTime date, out bool allDay)
    {
        date = default;
        allDay = false;
        if (!period.TryGetProperty(field, out var value) || value.ValueKind != JsonValueKind.Object) return false;
        if (value.TryGetProperty("date", out var day) && day.ValueKind == JsonValueKind.String)
        {
            allDay = true;
            return DateTime.TryParseExact(day.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
        }
        if (!value.TryGetProperty("dateTime", out var time) ||
            !DateTimeOffset.TryParse(time.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var instant))
            return false;
        date = instant.LocalDateTime;
        return true;
    }
}

internal static class CalendarPreferences
{
    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Notchion");
    private static readonly string PathName = Path.Combine(Folder, "hidden-calendars.json");

    public static HashSet<string> Load()
    {
        try
        {
            if (File.Exists(PathName)) return JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(PathName)) ?? [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        return [];
    }

    public static void Save(HashSet<string> hidden)
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(PathName, JsonSerializer.Serialize(hidden));
    }
}

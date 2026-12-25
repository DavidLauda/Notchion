using System.Text.Json.Serialization;

namespace Notchion;

internal sealed record NotionSettings(
    string Token,
    string DatabaseId,
    string DataSourceId,
    string TitlePropertyId,
    string DuePropertyId,
    string CompletionPropertyId,
    string CompletionType,
    string? DoneStatusId,
    string? ReopenStatusId,
    NotionDateFilter? DateFilter = null)
{
    [JsonIgnore]
    public NotionDateFilter EffectiveDateFilter => DateFilter ?? NotionDateFilter.Default;
}

internal enum DueDateRange { Today, NextSevenDays, NextThirtyDays, Upcoming, None }

internal sealed record NotionDateFilter(DueDateRange Range, bool IncludeOverdue, bool IncludeUndated)
{
    public static NotionDateFilter Default { get; } = new(DueDateRange.Today, false, true);

    // Null leaves the future end of the range open.
    public DateOnly? EndExclusive(DateOnly today) => Range switch
    {
        DueDateRange.None => today,
        DueDateRange.Today => today.AddDays(1),
        DueDateRange.NextSevenDays => today.AddDays(7),
        DueDateRange.NextThirtyDays => today.AddDays(30),
        _ => null
    };
}

internal sealed record NotionDataSource(string Id, string Name);
internal sealed record NotionStatus(string Id, string Name, string Group, string Color = "default")
{
    public bool IsComplete => Group.Equals("Complete", StringComparison.OrdinalIgnoreCase);
    public string DisplayColor => Color != "default" ? Color : Group.ToLowerInvariant() switch
    {
        "complete" => "green",
        "in progress" => "blue",
        _ => "gray"
    };
}
internal sealed record NotionProperty(string Id, string Name, string Type, NotionStatus[] Options);

internal sealed record NotchTask(
    string Title, string Time, bool Done = false, string? PageId = null, string? StatusId = null,
    bool IsUndated = false)
{
    public string? StatusName { get; init; }
    public string StatusColor { get; init; } = "gray";
    public bool HasStatus => StatusName is not null;
    public DateOnly? DueDay { get; init; }
    public string? DueStart { get; init; }
    public string? DueEnd { get; init; }
    public bool Editable => PageId != null;
}

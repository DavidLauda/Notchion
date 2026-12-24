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
    string? ReopenStatusId);

internal sealed record NotionDataSource(string Id, string Name);
internal sealed record NotionStatus(string Id, string Name, string Group);
internal sealed record NotionProperty(string Id, string Name, string Type, NotionStatus[] Options);

internal sealed record NotchTask(
    string Title, string Time, bool Done = false, string? PageId = null, string? StatusId = null);

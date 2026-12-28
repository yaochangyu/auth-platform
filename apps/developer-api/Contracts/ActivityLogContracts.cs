namespace DeveloperApi.Contracts;

public record ActivityLogItem(
    long Id,
    DateTimeOffset OccurredAt,
    string Action,
    string Summary,
    string Actor);

public record ActivityLogListResponse(
    IReadOnlyList<ActivityLogItem> Items,
    int Total,
    int Page,
    int PageSize);

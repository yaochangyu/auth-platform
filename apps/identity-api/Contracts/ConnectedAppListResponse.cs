namespace IdentityApi.Contracts;

public record ConnectedAppListResponse(IReadOnlyList<ConnectedAppDto> Items, int TotalCount);

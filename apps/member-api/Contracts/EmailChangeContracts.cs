namespace MemberApi.Contracts;

public record RequestEmailChangeRequest(string NewEmail, string CurrentPassword);

public record RequestEmailChangeResponse(string Message);

public record ConfirmEmailChangeResponse(Guid MemberId, string Email, string Message);

namespace IdentityApi.Contracts;

// 已啟用 2FA 時須再帶第二因子（Code、RecoveryCode、EmailCode 擇一）。
public record RequestEmailChangeRequest(string NewEmail, string CurrentPassword, string? Code = null, string? RecoveryCode = null, string? EmailCode = null);

public record RequestEmailChangeResponse(string Message);

public record ConfirmEmailChangeResponse(Guid MemberId, string Email, string Message);

namespace IdentityApi.Contracts;

public record TotpSetupRequest(string CurrentPassword);

public record TotpSetupResponse(string Secret, string OtpauthUri);

public record TotpCodeRequest(string Code);

public record RecoveryCodesResponse(IReadOnlyList<string> RecoveryCodes);

// 關閉 2FA 與重新產生復原碼共用：密碼＋第二因子（Code 或 RecoveryCode 擇一）。
public record SecondFactorRequest(string CurrentPassword, string? Code = null, string? RecoveryCode = null, string? EmailCode = null);

public record EmailOtpSendRequest(string CurrentPassword, string Purpose);

public record EmailOtpCodeRequest(string Code);

public record EmailOtpLoginSendRequest(string ChallengeToken);

public record TwoFactorStatusResponse(bool Enabled, bool TotpEnabled, bool EmailOtpEnabled, bool EmailOtpOnly, int RecoveryCodesRemaining);

namespace MemberApi.Contracts;

public record TotpSetupRequest(string CurrentPassword);

public record TotpSetupResponse(string Secret, string OtpauthUri);

public record TotpCodeRequest(string Code);

public record RecoveryCodesResponse(IReadOnlyList<string> RecoveryCodes);

// 關閉 2FA 與重新產生復原碼共用：密碼＋第二因子（Code 或 RecoveryCode 擇一）。
public record SecondFactorRequest(string CurrentPassword, string? Code = null, string? RecoveryCode = null);

public record TwoFactorStatusResponse(bool Enabled, bool TotpEnabled, int RecoveryCodesRemaining);

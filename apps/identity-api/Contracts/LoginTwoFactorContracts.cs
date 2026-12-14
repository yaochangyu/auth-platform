namespace IdentityApi.Contracts;

public record TwoFactorChallengeResponse(bool TwoFactorRequired, string ChallengeToken, int ExpiresInSeconds, string[] Methods, string DefaultMethod);

public record TwoFactorLoginRequest(string ChallengeToken, string? Code = null, string? RecoveryCode = null, string? ReturnUrl = null, string? EmailCode = null, bool TrustDevice = false);

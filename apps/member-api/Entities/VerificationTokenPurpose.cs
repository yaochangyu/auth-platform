namespace MemberApi.Entities;

public enum VerificationTokenPurpose
{
    EmailVerification,
    PasswordReset,
    EmailChange,
    TwoFactorChallenge,
}

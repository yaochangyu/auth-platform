namespace IdentityApi.Entities;

public enum VerificationTokenPurpose
{
    EmailVerification,
    PasswordReset,
    EmailChange,
    TwoFactorChallenge,
    SetPassword,
    ExpiredPasswordChange,
    EmployeeEmailVerification,
}

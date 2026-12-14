namespace IdentityApi.Handlers;

public enum ResetPasswordOutcome
{
    Success,
    TokenNotFound,
    TokenExpiredOrUsed,
}

using IdentityApi.Contracts;

namespace IdentityApi.Handlers;

public enum VerifyEmailOutcome
{
    Verified,
    TokenNotFound,
    TokenExpiredOrUsed,
    MemberNotPending,
}

public record VerifyEmailResult(VerifyEmailOutcome Outcome, VerifyEmailResponse? Response);

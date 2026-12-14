using IdentityApi.Contracts;
using IdentityApi.Entities;

namespace IdentityApi.Handlers;

public enum LoginOutcome
{
    Success,
    InvalidCredentials,
    MemberPending,
    MemberSuspended,
    AccountLocked,
    TwoFactorRequired,
}

public record LoginResult(
    LoginOutcome Outcome,
    LoginResponse? Response,
    Member? Member,
    int? FailedLoginAttempts = null,
    DateTimeOffset? LockoutEndAt = null,
    TwoFactorChallengeResponse? Challenge = null,
    bool ViaTrustedDevice = false);

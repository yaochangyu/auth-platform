using IdentityApi.Contracts;
using IdentityApi.Entities;

namespace IdentityApi.Handlers;

public enum LoginOutcome
{
    Success,
    InvalidCredentials,
    MemberPending,
    MemberSuspended,
    TwoFactorRequired,
    PasswordExpired,
}

public record LoginResult(
    LoginOutcome Outcome,
    LoginResponse? Response,
    Member? Member,
    TwoFactorChallengeResponse? Challenge = null,
    bool ViaTrustedDevice = false,
    string? ChangeToken = null,
    string? Trigger = null);

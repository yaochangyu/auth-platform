using IdentityApi.Contracts;

namespace IdentityApi.Handlers;

public enum RegisterOutcome
{
    Created,
    EmailAlreadyActive,
}

public record RegisterResult(RegisterOutcome Outcome, RegisterResponse? Response);

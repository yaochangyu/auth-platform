using IdentityApi.Entities;

namespace IdentityApi.Handlers;

public enum ChangePasswordOutcome
{
    Success,
    InvalidCurrentPassword,
}

public record ChangePasswordResult(ChangePasswordOutcome Outcome, Member? Member);

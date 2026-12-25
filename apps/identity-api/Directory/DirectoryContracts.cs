using IdentityApi.Entities;

namespace IdentityApi.Directories;

public sealed record DirectoryPasswordState(
    Guid EntryUuid,
    DateTimeOffset? PasswordChangedAt,
    bool PasswordResetRequired,
    DateTimeOffset? EndTime);

public sealed record CredentialVerificationResult(
    bool Succeeded,
    DirectoryPasswordState? State = null,
    bool DriftDetected = false);

public interface ICredentialVerifier
{
    Task<CredentialVerificationResult> VerifyAsync(Member member, string password, CancellationToken cancellationToken);
}

public interface IDirectoryAccounts
{
    Task<DateTimeOffset?> ChangeOwnPasswordAsync(
        Member member,
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken);

    Task<DateTimeOffset?> SetPasswordAsync(
        Member member,
        string newPassword,
        bool mustChange,
        CancellationToken cancellationToken);

    Task<DirectoryPasswordState> ReadStateAsync(Member member, CancellationToken cancellationToken);

    Task CheckHealthAsync(CancellationToken cancellationToken);
}

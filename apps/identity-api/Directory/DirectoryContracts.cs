using IdentityApi.Entities;

namespace IdentityApi.Directories;

public sealed record DirectoryPasswordState(
    Guid EntryUuid,
    DateTimeOffset? PasswordChangedAt,
    bool PasswordResetRequired,
    DateTimeOffset? EndTime);

public sealed record DirectoryEntrySnapshot(
    Guid MemberId,
    Guid EntryUuid,
    string? Mail,
    DateTimeOffset? PasswordChangedAt,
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

    Task<(Guid EntryUuid, DateTimeOffset? PasswordChangedAt)> CreateEmployeeAsync(
        Guid memberId,
        string email,
        string temporaryPassword,
        CancellationToken cancellationToken);

    Task DeleteEntryAsync(Guid memberId, CancellationToken cancellationToken);

    Task SetEndTimeAsync(Guid memberId, bool suspended, CancellationToken cancellationToken);

    Task UpdateMailAsync(Guid memberId, string email, CancellationToken cancellationToken);

    Task<IReadOnlyList<DirectoryEntrySnapshot>> ListAllEntriesAsync(CancellationToken cancellationToken);

    Task<DirectoryEntrySnapshot?> TryReadEntryAsync(Guid memberId, CancellationToken cancellationToken);

    Task CheckHealthAsync(CancellationToken cancellationToken);
}

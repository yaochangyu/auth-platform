using IdentityApi.Entities;

namespace IdentityApi.Repositories;

public interface IMemberRepository
{
    Task<Member?> FindByEmailAsync(string email, CancellationToken cancellationToken);

    // 只回傳「已驗證」該手機的會員。
    Task<Member?> FindByPhoneAsync(string phoneNumber, CancellationToken cancellationToken);

    Task ClearUnverifiedPhoneHoldersAsync(string phoneNumber, Guid exceptMemberId, CancellationToken cancellationToken);

    Task<Member?> FindByIdAsync(Guid id, CancellationToken cancellationToken);

    Task<VerificationToken?> FindVerificationTokenByHashAsync(string tokenHash, CancellationToken cancellationToken);

    /// <summary>直接查資料庫，不受追蹤中實體的記憶體值影響。</summary>
    Task<bool> IsVerificationTokenUsedAsync(Guid tokenId, CancellationToken cancellationToken);

    Task<List<VerificationToken>> FindActiveVerificationTokensAsync(Guid memberId, VerificationTokenPurpose purpose, CancellationToken cancellationToken);

    /// <summary>不分大小寫查會員：完全相符優先；沒有完全相符且只有一筆僅大小寫不同時採用該筆。</summary>
    Task<Member?> FindByEmailIgnoreCaseAsync(string email, CancellationToken cancellationToken);

    Task<VerificationToken?> FindLatestVerificationTokenAsync(Guid memberId, VerificationTokenPurpose purpose, CancellationToken cancellationToken);

    void AddMember(Member member);

    void AddVerificationToken(VerificationToken verificationToken);

    void AddOutboxMessage(OutboxMessage outboxMessage);

    void AddTrustedDevice(TrustedDevice trustedDevice);

    Task<bool> IsTrustedDeviceAsync(Guid memberId, string tokenHash, DateTimeOffset now, CancellationToken cancellationToken);

    // 清除該會員全部信任記錄（只改追蹤中的實體，由呼叫端的 SaveChanges 一併提交）。
    Task RemoveTrustedDevicesAsync(Guid memberId, CancellationToken cancellationToken);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}

using MemberApi.Domain;
using MemberApi.Entities;

namespace MemberApi.Repositories;

public interface IMemberRepository
{
    Task<Member?> FindByEmailAsync(string email, CancellationToken cancellationToken);

    Task<Member?> FindByPhoneAsync(string phoneNumber, CancellationToken cancellationToken);

    Task<Member?> FindByIdAsync(Guid id, CancellationToken cancellationToken);

    Task<VerificationToken?> FindVerificationTokenByHashAsync(string tokenHash, CancellationToken cancellationToken);

    Task<List<VerificationToken>> FindActiveVerificationTokensAsync(Guid memberId, VerificationTokenPurpose purpose, CancellationToken cancellationToken);

    Task<VerificationToken?> FindLatestVerificationTokenAsync(Guid memberId, VerificationTokenPurpose purpose, CancellationToken cancellationToken);

    void AddMember(Member member);

    void AddVerificationToken(VerificationToken verificationToken);

    void AddOutboxMessage(OutboxMessage outboxMessage);

    void AddTrustedDevice(TrustedDevice trustedDevice);

    Task<bool> IsTrustedDeviceAsync(Guid memberId, string tokenHash, DateTimeOffset now, CancellationToken cancellationToken);

    // 清除該會員全部信任記錄（只改追蹤中的實體，由呼叫端的 SaveChanges 一併提交）。
    Task RemoveTrustedDevicesAsync(Guid memberId, CancellationToken cancellationToken);

    /// <summary>
    /// 鎖定列後以 LoginLockoutPolicy 計算並寫回登入失敗狀態（列鎖需要交易），回傳新狀態；會員不存在回傳 null。
    /// 並行的密碼錯誤因列鎖而序列化，計數不會 Lost Update。
    /// </summary>
    Task<LoginLockoutState?> RegisterFailedLoginAsync(Guid memberId, DateTimeOffset now, CancellationToken cancellationToken);

    Task RevokeAllTokensForMemberAsync(Guid memberId, CancellationToken cancellationToken);

    // 登出所有裝置專用：撤銷該會員的 OAuth token 與 authorization（改密碼、重設密碼只撤銷 token，行為不變）。
    Task RevokeAllOAuthGrantsForMemberAsync(Guid memberId, CancellationToken cancellationToken);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}

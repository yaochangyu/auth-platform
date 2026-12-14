using MemberApi.Domain;
using MemberApi.Entities;

namespace MemberApi.Repositories;

public interface IMemberRepository
{
    Task<Member?> FindByEmailAsync(string email, CancellationToken cancellationToken);

    // 只回傳「已驗證」該手機的會員。
    Task<Member?> FindByPhoneAsync(string phoneNumber, CancellationToken cancellationToken);

    Task ClearUnverifiedPhoneHoldersAsync(string phoneNumber, Guid exceptMemberId, CancellationToken cancellationToken);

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
    // 原子的「鎖定判斷＋比對密碼＋計數」：以列鎖（FOR UPDATE）把同一會員的並行嘗試排隊，
    // 讀到鎖定就不比對密碼，失敗當場計數，所以並行請求也不可能超過鎖定門檻的猜測次數。
    Task<PasswordAttemptResult> AttemptPasswordAsync(Guid memberId, Func<bool> verifyPassword, DateTimeOffset now, CancellationToken cancellationToken);

    // 第二因子版本：同一把列鎖內完成「鎖定判斷→驗證（含消耗驗證碼）→計數」，並行猜測不會超過鎖定門檻。
    Task<PasswordAttemptResult> AttemptSecondFactorAsync(Guid memberId, Func<Task<bool>> verifySecondFactor, DateTimeOffset now, CancellationToken cancellationToken);

    Task<LoginLockoutState?> RegisterFailedLoginAsync(Guid memberId, DateTimeOffset now, CancellationToken cancellationToken);

    Task RevokeAllTokensForMemberAsync(Guid memberId, CancellationToken cancellationToken);

    // 登出所有裝置專用：撤銷該會員的 OAuth token 與 authorization（改密碼、重設密碼只撤銷 token，行為不變）。
    Task RevokeAllOAuthGrantsForMemberAsync(Guid memberId, CancellationToken cancellationToken);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}

public enum PasswordAttemptOutcome { Locked, Failed, Verified }

public record PasswordAttemptResult(PasswordAttemptOutcome Outcome, LoginLockoutState Lockout);

using IdentityApi.Contracts;
using IdentityApi.Directories;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Repositories;
using IdentityApi.Security;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace IdentityApi.Handlers;

public enum ExpiredPasswordChangeOutcome
{
    Success,
    InvalidToken,
    MissingCurrentPassword,
    InvalidCurrentPassword,
}

public sealed record ExpiredPasswordChangeResult(
    ExpiredPasswordChangeOutcome Outcome,
    LoginResponse? Response = null);

// #113：到期密碼通過登入驗證後，只能用短效、單次的票證設定新密碼。
public class ExpiredPasswordHandler(
    IdentityApiDbContext dbContext,
    IMemberRepository memberRepository,
    ICredentialVerifier credentialVerifier,
    LoginGuard loginGuard,
    PasswordChanger passwordChanger,
    SecurityAudit audit,
    TimeProvider timeProvider,
    ILogger<ExpiredPasswordHandler> logger)
{
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(10);

    // Payload＝「簽發當下的 Security Stamp|returnUrl」：戳記一變（重設、改密碼、管理員異動）票證即失效。
    public async Task<string> IssueAsync(Member member, string? returnUrl, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        await memberRepository.InvalidateAsync(member.Id, VerificationTokenPurpose.ExpiredPasswordChange, now, cancellationToken);
        var rawToken = VerificationTokenGenerator.Generate();
        memberRepository.AddVerificationToken(new VerificationToken
        {
            Id = Guid.NewGuid(),
            MemberId = member.Id,
            TokenHash = VerificationTokenHasher.Hash(rawToken),
            Purpose = VerificationTokenPurpose.ExpiredPasswordChange,
            Payload = $"{member.SecurityStamp}|{returnUrl}",
            ExpiresAt = now + TokenLifetime,
            CreatedAt = now,
        });
        await memberRepository.SaveChangesAsync(cancellationToken);
        return rawToken;
    }

    public async Task<ExpiredPasswordChangeResult> ChangeAsync(
        string changeToken,
        string? currentPassword,
        string newPassword,
        CancellationToken cancellationToken)
    {
        var token = await memberRepository.FindVerificationTokenByHashAsync(VerificationTokenHasher.Hash(changeToken), cancellationToken);
        if (token is null || token.Purpose != VerificationTokenPurpose.ExpiredPasswordChange || token.UsedAt is not null
            || token.ExpiresAt <= timeProvider.GetUtcNow())
        {
            return new(ExpiredPasswordChangeOutcome.InvalidToken);
        }

        var member = token.Member!;
        var parts = (token.Payload ?? string.Empty).Split('|', 2);
        var key = LoginSubject.Member(member.Id).Key;
        if (member.Status != MemberStatus.Active || parts[0] != member.SecurityStamp
            || await dbContext.LoginThrottles.AnyAsync(row => row.AccountKey == key && row.DisabledAt != null, cancellationToken))
        {
            return new(ExpiredPasswordChangeOutcome.InvalidToken);
        }

        if (member.AuthSource == AuthSources.Ldap)
        {
            if (string.IsNullOrEmpty(currentPassword))
            {
                return new(ExpiredPasswordChangeOutcome.MissingCurrentPassword);
            }

            // D12：以資料庫 session-level advisory lock 涵蓋「比對＋寫入」全程，跨實例排隊且不與 LoginGuard／PasswordChanger 交易衝突。
            await using var lockConnection = new NpgsqlConnection(dbContext.Database.GetConnectionString());
            await lockConnection.OpenAsync(cancellationToken);
            await using (var lockCommand = lockConnection.CreateCommand())
            {
                lockCommand.CommandText = "select pg_advisory_lock(hashtext(@lock_key))";
                lockCommand.Parameters.AddWithValue("lock_key", $"expired-pw:{member.Id:D}");
                await lockCommand.ExecuteNonQueryAsync(cancellationToken);
            }

            try
            {
                // A9：必須在鎖內先重查票證是否已被並行請求消耗，再比對密碼，避免第二個請求誤計密碼錯誤次數。
                var verified = await loginGuard.PasswordWithCheckAsync(
                    LoginSubject.Member(member.Id),
                    PasswordReentryGuard.ReentryMethod,
                    () => dbContext.VerificationTokens.AnyAsync(candidate => candidate.Id == token.Id && candidate.UsedAt == null, cancellationToken),
                    async () =>
                    {
                        var result = await credentialVerifier.VerifyAsync(member, currentPassword, cancellationToken);
                        if (result.DriftDetected)
                        {
                            await audit.WriteIndependentAsync(
                                member.Id,
                                AuditActions.LdapDrift,
                                new { reason = "entry_uuid_mismatch", authSource = member.AuthSource },
                                cancellationToken);
                            return false;
                        }

                        return result.Succeeded;
                    },
                    resetOnSuccess: true,
                    cancellationToken);

                if (verified is null)
                {
                    return new(ExpiredPasswordChangeOutcome.InvalidToken);
                }

                if (verified == false)
                {
                    return new(ExpiredPasswordChangeOutcome.InvalidCurrentPassword);
                }

                return await this.ApplyAndBuildResponseAsync(member, currentPassword, newPassword, token, parts, cancellationToken);
            }
            finally
            {
                // 連線池下次取用時才重置 session，歸還前必須明確解鎖。
                try
                {
                    await using var unlockCommand = lockConnection.CreateCommand();
                    unlockCommand.CommandText = "select pg_advisory_unlock(hashtext(@lock_key))";
                    unlockCommand.Parameters.AddWithValue("lock_key", $"expired-pw:{member.Id:D}");
                    // 請求已取消時仍要解鎖。
                    await unlockCommand.ExecuteNonQueryAsync(CancellationToken.None);
                }
                catch (Exception exception)
                {
                    // 不可遮蔽原例外；清除連線池讓仍帶鎖的連線在歸還時直接關閉。
                    logger.LogWarning(exception, "Failed to release expired password advisory lock for member {MemberId}", member.Id);
                    NpgsqlConnection.ClearPool(lockConnection);
                }
            }
        }

        return await this.ApplyAndBuildResponseAsync(member, null, newPassword, token, parts, cancellationToken);
    }

    private async Task<ExpiredPasswordChangeResult> ApplyAndBuildResponseAsync(
        Member member,
        string? currentPassword,
        string newPassword,
        VerificationToken token,
        string[] parts,
        CancellationToken cancellationToken)
    {
        try
        {
            await passwordChanger.ApplyAsync(
                member,
                currentPassword,
                newPassword,
                exceptSessionId: null,
                consume: token,
                AuditActions.PasswordChange,
                new { trigger = "expired", authSource = member.AuthSource },
                cancellationToken);
        }
        catch (PasswordTokenConsumedException)
        {
            return new(ExpiredPasswordChangeOutcome.InvalidToken);
        }
        catch (DirectoryInvalidCredentialsException)
        {
            return new(ExpiredPasswordChangeOutcome.InvalidCurrentPassword);
        }

        var returnUrl = parts.Length > 1 && parts[1].Length > 0 ? parts[1] : null;
        return new(ExpiredPasswordChangeOutcome.Success, new LoginResponse(member.Id, member.Email, member.DisplayName, member.Status, returnUrl));
    }
}

using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Repositories;
using IdentityApi.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Handlers;

public class LogoutAllDevicesHandler(
    IdentityApiDbContext dbContext,
    IMemberRepository memberRepository,
    IConnectedAppRepository connectedApps,
    IPasswordHasher<Member> passwordHasher,
    SessionStore sessionStore,
    TimeProvider timeProvider,
    PasswordReentryGuard passwordGuard)
{
    public const string NotificationSubject = "您已登出所有其他裝置";

    // 回傳 false 表示目前密碼不正確（不做任何撤銷）。不輪替 Security Stamp，Security Stamp 只用於改密碼與重設密碼。
    public async Task<bool> HandleAsync(Guid memberId, Guid currentSessionId, LogoutAllDevicesRequest request, CancellationToken cancellationToken)
    {
        var member = await memberRepository.FindByIdAsync(memberId, cancellationToken);
        if (!await passwordGuard.VerifyAsync(member, request.CurrentPassword, cancellationToken))
        {
            return false;
        }

        // Session 撤銷、通知信（Outbox）與 OAuth 撤銷同一交易；須在密碼驗證之後才開始（LoginGuard 自己開交易）。
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.Database.ExecuteSqlAsync($"select 1 from members where id = {member!.Id} for no key update", cancellationToken);
        await dbContext.Entry(member).ReloadAsync(cancellationToken);
        await sessionStore.StageRevokeForMemberAsync(member.Id, currentSessionId, cancellationToken);
        await memberRepository.InvalidateAsync(member.Id, VerificationTokenPurpose.EmailChange, timeProvider.GetUtcNow(), cancellationToken);
        // 不輪替戳記，到期變更票證要明確作廢（#113）。
        await memberRepository.InvalidateAsync(member.Id, VerificationTokenPurpose.ExpiredPasswordChange, timeProvider.GetUtcNow(), cancellationToken);
        await memberRepository.RemoveTrustedDevicesAsync(member.Id, cancellationToken);
        memberRepository.AddOutboxMessage(new OutboxMessage
        {
            Id = Guid.NewGuid(),
            ToEmail = member.Email,
            Subject = NotificationSubject,
            Body = "您的帳號剛剛執行了「登出所有裝置」：除目前操作的裝置外，其他裝置的登入與第三方應用程式的授權都已失效。若不是您本人操作，請立即重設密碼。",
            CreatedAt = timeProvider.GetUtcNow(),
            MaxRetries = OutboxMessage.NotificationMaxRetries,
        });
        await memberRepository.SaveChangesAsync(cancellationToken);
        await connectedApps.RevokeAllGrantsAsync(member.Id, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return true;
    }
}

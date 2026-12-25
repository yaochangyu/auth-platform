using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Repositories;
using IdentityApi.Security;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Handlers;

public class VerifyEmailHandler(IMemberRepository memberRepository, IdentityApiDbContext dbContext, TimeProvider timeProvider)
{
    public async Task<VerifyEmailResult> VerifyAsync(VerifyEmailRequest request, CancellationToken cancellationToken)
    {
        var tokenHash = VerificationTokenHasher.Hash(request.VerificationToken);
        // 先以 AsNoTracking 取得 MemberId，開交易鎖定會員列後再以追蹤模式重讀權杖與會員，避免併發作廢期間寫入過時狀態。
        var tokenMeta = await dbContext.VerificationTokens
            .AsNoTracking()
            .Where(t => t.TokenHash == tokenHash)
            .Select(t => new { t.MemberId, t.Purpose })
            .SingleOrDefaultAsync(cancellationToken);
        // A2：嚴格限制只接受 EmailVerification 或 EmployeeEmailVerification，避免拿 changeToken 等其他權杖冒充。
        if (tokenMeta is null || tokenMeta.Purpose is not (VerificationTokenPurpose.EmailVerification or VerificationTokenPurpose.EmployeeEmailVerification))
        {
            return new VerifyEmailResult(VerifyEmailOutcome.TokenNotFound, null);
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.Database.ExecuteSqlAsync($"select 1 from members where id = {tokenMeta.MemberId} for update", cancellationToken);

        var token = await memberRepository.FindVerificationTokenByHashAsync(tokenHash, cancellationToken);
        if (token is null)
        {
            return new VerifyEmailResult(VerifyEmailOutcome.TokenNotFound, null);
        }

        var now = timeProvider.GetUtcNow();
        if (token.UsedAt is not null || token.ExpiresAt < now)
        {
            return new VerifyEmailResult(VerifyEmailOutcome.TokenExpiredOrUsed, null);
        }

        var member = token.Member!;
        if (token.Purpose == VerificationTokenPurpose.EmployeeEmailVerification)
        {
            if (member.AuthSource != AuthSources.Ldap)
            {
                return new VerifyEmailResult(VerifyEmailOutcome.TokenNotFound, null);
            }

            if (member.EmailVerifiedAt is not null)
            {
                return new VerifyEmailResult(VerifyEmailOutcome.MemberNotPending, null);
            }

            token.UsedAt = now;
            member.EmailVerifiedAt = now;
            await memberRepository.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return new VerifyEmailResult(
                VerifyEmailOutcome.Verified,
                new VerifyEmailResponse(member.Id, member.Email, member.Status, "員工信箱驗證成功。"));
        }

        if (member.Status != MemberStatus.Pending)
        {
            return new VerifyEmailResult(VerifyEmailOutcome.MemberNotPending, null);
        }

        token.UsedAt = now;
        member.Status = MemberStatus.Active;
        member.EmailVerifiedAt = now;

        await memberRepository.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var response = new VerifyEmailResponse(
            member.Id,
            member.Email,
            MemberStatus.Active,
            "信箱驗證成功，會員身分已啟用，現在可登入使用。");

        return new VerifyEmailResult(VerifyEmailOutcome.Verified, response);
    }
}

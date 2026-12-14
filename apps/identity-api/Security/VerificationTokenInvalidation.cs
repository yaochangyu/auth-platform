using IdentityApi.Entities;
using IdentityApi.Repositories;

namespace IdentityApi.Security;

public static class VerificationTokenInvalidation
{
    // 作廢該會員尚未使用的某用途權杖；只改追蹤中的實體，由呼叫端的 SaveChanges 一併提交。
    public static async Task InvalidateAsync(
        this IMemberRepository memberRepository,
        Guid memberId,
        VerificationTokenPurpose purpose,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        foreach (var token in await memberRepository.FindActiveVerificationTokensAsync(memberId, purpose, cancellationToken))
        {
            token.UsedAt = now;
        }
    }
}

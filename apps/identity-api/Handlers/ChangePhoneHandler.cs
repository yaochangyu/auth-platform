using IdentityApi.Contracts;
using IdentityApi.Entities;
using IdentityApi.Repositories;
using IdentityApi.Security;
using IdentityApi.Sms;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace IdentityApi.Handlers;

public enum ChangePhoneOutcome
{
    Changed,
    InvalidPassword,
    MemberNotActive,
    PhoneUnchanged,
    InvalidCode,
    CodeExpired,
    MaxAttemptsReached,
    PhoneAlreadyBound,
}

public record ChangePhoneResult(ChangePhoneOutcome Outcome, ChangePhoneResponse? Response = null, string? Detail = null);

public class ChangePhoneHandler(
    IMemberRepository memberRepository,
    IPasswordHasher<Member> passwordHasher,
    ISmsOtpService smsOtpService,
    TimeProvider timeProvider,
    PasswordReentryGuard passwordGuard)
{
    public const string NotificationSubject = "您的手機號碼已變更";

    public async Task<ChangePhoneResult> HandleAsync(Guid memberId, ChangePhoneRequest request, CancellationToken cancellationToken)
    {
        // 先驗密碼：密碼錯誤不消耗簡訊驗證碼，也不讓人在沒有密碼時試驗證碼。
        var member = await memberRepository.FindByIdAsync(memberId, cancellationToken);
        if (!await passwordGuard.VerifyAsync(member, request.CurrentPassword, cancellationToken))
        {
            return new ChangePhoneResult(ChangePhoneOutcome.InvalidPassword);
        }

        if (member.Status != MemberStatus.Active)
        {
            return new ChangePhoneResult(ChangePhoneOutcome.MemberNotActive);
        }

        // 已驗證的同一支號碼沒有變更的必要；註冊時填寫但從未驗證的號碼，允許用同一支補驗證。
        if (member.PhoneNumber == request.PhoneNumber && member.PhoneVerifiedAt is not null)
        {
            return new ChangePhoneResult(ChangePhoneOutcome.PhoneUnchanged);
        }

        var otp = await smsOtpService.VerifyOtpAsync(request.PhoneNumber, request.Code, SmsOtpPurpose.PhoneVerification, cancellationToken);
        if (!otp.Success)
        {
            var outcome = otp.IsExpired ? ChangePhoneOutcome.CodeExpired
                : otp.MaxAttemptsReached ? ChangePhoneOutcome.MaxAttemptsReached
                : ChangePhoneOutcome.InvalidCode;
            return new ChangePhoneResult(outcome, Detail: otp.ErrorMessage);
        }

        if (await memberRepository.FindByPhoneAsync(request.PhoneNumber, cancellationToken) is { } owner && owner.Id != member.Id)
        {
            return new ChangePhoneResult(ChangePhoneOutcome.PhoneAlreadyBound, Detail: "此手機號碼已被其他會員帳號綁定。");
        }

        var now = timeProvider.GetUtcNow();
        await memberRepository.ClearUnverifiedPhoneHoldersAsync(request.PhoneNumber, member.Id, cancellationToken);
        member.PhoneNumber = request.PhoneNumber;
        member.PhoneVerifiedAt = now;
        member.UpdatedAt = now;
        memberRepository.AddOutboxMessage(new OutboxMessage
        {
            Id = Guid.NewGuid(),
            ToEmail = member.Email,
            Subject = NotificationSubject,
            Body = $"您的帳號已綁定新的手機號碼 {Mask(request.PhoneNumber)}。若不是您本人操作，請立即變更密碼並聯絡客服。",
            CreatedAt = now,
            MaxRetries = OutboxMessage.NotificationMaxRetries,
        });

        try
        {
            await memberRepository.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // 兩位會員同時綁同一支號碼：唯一索引擋下後到者。
            return new ChangePhoneResult(ChangePhoneOutcome.PhoneAlreadyBound, Detail: "此手機號碼已被其他會員帳號綁定。");
        }

        return new ChangePhoneResult(ChangePhoneOutcome.Changed, new ChangePhoneResponse(member.PhoneNumber, now, "手機號碼已更新。"));
    }

    private static string Mask(string phone) => new string('*', phone.Length - 3) + phone[^3..];
}

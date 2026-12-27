using IdentityApi.Repositories;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using FluentValidation;
using IdentityApi.Contracts;
using IdentityApi.Domain;
using IdentityApi.Entities;
using IdentityApi.Handlers;
using IdentityApi.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace IdentityApi.Controllers;

[Route("api/v1/member")]
[Authorize]
public class MemberController(
    IGetMemberProfileHandler getMemberProfileHandler,
    IUpdateMemberProfileHandler updateMemberProfileHandler,
    IChangePasswordHandler changePasswordHandler,
    SetPasswordHandler setPasswordHandler,
    IListConnectedAppsHandler listConnectedAppsHandler,
    IRevokeConnectedAppHandler revokeConnectedAppHandler,
    LogoutAllDevicesHandler logoutAllDevicesHandler,
    ListLoginAttemptsHandler listLoginAttemptsHandler,
    SessionDevicesHandler sessionDevicesHandler,
    EmailChangeHandler emailChangeHandler,
    ChangePhoneHandler changePhoneHandler,
    TwoFactorHandler twoFactorHandler,
    IValidator<TotpSetupRequest> totpSetupValidator,
    IValidator<TotpCodeRequest> totpCodeValidator,
    IValidator<SecondFactorRequest> secondFactorValidator,
    IValidator<EmailOtpSendRequest> emailOtpSendValidator,
    IValidator<EmailOtpCodeRequest> emailOtpCodeValidator,
    IValidator<ChangePhoneRequest> changePhoneValidator,
    IValidator<RequestEmailChangeRequest> requestEmailChangeValidator,
    IValidator<LogoutAllDevicesRequest> logoutAllDevicesValidator,
    IValidator<ChangePasswordRequest> changePasswordValidator,
    IValidator<SetPasswordRequest> setPasswordValidator,
    IValidator<UpdateMemberProfileRequest> updateMemberProfileValidator,
    OpenIddict.Abstractions.IOpenIddictApplicationManager applications,
    IdentityApi.OAuth.FieldConsentService fieldConsents,
    IdentityApi.Infrastructure.Persistence.IdentityApiDbContext dbContext,
    IConnectedAppRepository connectedAppRepository) : IdentityApiControllerBase
{
    [HttpGet("profile")]
    [AllowWithoutTwoFactor]
    [Authorize(Policy = "ProfileAccess")]
    [ProducesResponseType(typeof(MemberProfileResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetProfile(CancellationToken cancellationToken)
    {
        var memberId = this.CurrentMemberId();
        if (memberId == Guid.Empty)
        {
            return this.MemberNotFoundProblem();
        }

        if (this.User.Identity?.AuthenticationType != CookieAuthenticationDefaults.AuthenticationScheme)
        {
            var clientId = this.User.FindFirstValue(OpenIddict.Abstractions.OpenIddictConstants.Claims.ClientId);
            if (!string.IsNullOrEmpty(clientId))
            {
                var application = await applications.FindByClientIdAsync(clientId, cancellationToken);
                if (application is not null
                    && await applications.GetConsentTypeAsync(application, cancellationToken) != OpenIddict.Abstractions.OpenIddictConstants.ConsentTypes.Implicit)
                {
                    var member = await dbContext.Members.AsNoTracking().FirstOrDefaultAsync(x => x.Id == memberId, cancellationToken);
                    if (member is null)
                    {
                        return this.MemberNotFoundProblem();
                    }

                    var filtered = await fieldConsents.GetFilteredDataAsync(
                        member,
                        clientId,
                        OpenIddict.Abstractions.OpenIddictExtensions.GetAuthorizationId(this.User),
                        forUserInfo: false,
                        cancellationToken);
                    if (filtered is not null)
                    {
                        return this.Ok(filtered);
                    }
                }
            }
        }

        var profile = await getMemberProfileHandler.HandleAsync(memberId, cancellationToken);
        if (profile is null)
        {
            return this.MemberNotFoundProblem();
        }

        return this.Ok(profile);
    }

    [HttpPatch("profile")]
    [Authorize(Policy = "ProfileWriteAccess")]
    [ProducesResponseType(typeof(MemberProfileResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateProfile(
        UpdateMemberProfileRequest request,
        CancellationToken cancellationToken)
    {
        var validationResult = await updateMemberProfileValidator.ValidateAsync(request, cancellationToken);
        if (!validationResult.IsValid)
        {
            return this.ToValidationProblem(validationResult, "請求參數驗證失敗");
        }

        var memberId = this.CurrentMemberId();
        if (memberId == Guid.Empty)
        {
            return this.MemberNotFoundProblem();
        }

        var result = await updateMemberProfileHandler.HandleAsync(memberId, request, cancellationToken);
        return result.Outcome switch
        {
            UpdateMemberProfileOutcome.Success => this.Ok(result.Profile),
            UpdateMemberProfileOutcome.NotFound => this.MemberNotFoundProblem(),
            UpdateMemberProfileOutcome.BirthdayConflict => this.Problem(
                type: "https://auth.1111.com.tw/errors/attribute-conflict",
                title: "生日屬性已存在且受 Write-Once 保護，不允許覆寫",
                statusCode: StatusCodes.Status409Conflict),
            _ => throw new InvalidOperationException($"未知的更新結果: {result.Outcome}"),
        };
    }

    [HttpPut("password")]
    [AllowWithoutTwoFactor]
    [EnableRateLimiting(RateLimitingPolicies.Login)]
    [Authorize(Policy = "FirstPartyOnly")]
    [ProducesResponseType(typeof(ChangePasswordResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request, CancellationToken cancellationToken)
    {
        var validationResult = await changePasswordValidator.ValidateAsync(request, cancellationToken);
        if (!validationResult.IsValid)
        {
            return this.ToValidationProblem(validationResult, "請求參數驗證失敗");
        }

        var memberId = this.CurrentMemberId();

        // 此端點僅限第一方 Cookie，通過驗證的 Cookie 一定帶有 Session 識別碼；解析不到代表驗證流程有誤，明確報錯而非默默放行。
        var sessionId = Guid.TryParse(this.User.FindFirst(SessionClaimTypes.ClaimType)?.Value, out var parsedSessionId)
            ? parsedSessionId
            : throw new InvalidOperationException("已驗證的 Session Cookie 缺少 Session 識別碼。");
        var result = await changePasswordHandler.HandleAsync(memberId, sessionId, request, cancellationToken);
        if (result.Outcome == ChangePasswordOutcome.InvalidCurrentPassword)
        {
            return this.Problem(
                type: "https://auth.1111.com.tw/errors/invalid-credentials",
                title: "目前密碼不正確",
                statusCode: StatusCodes.Status401Unauthorized);
        }

        // 重新發行「當前」裝置的 Session Cookie，帶入剛刷新的安全戳記，確保操作裝置維持登入；
        // 其他裝置持有的舊 Cookie 因戳記不符，會在下次請求時被 OnValidatePrincipal 拒絕。
        // 沿用目前的 Session，僅帶入新的安全戳記。
        var principal = MemberClaimsFactory.Build(result.Member!, CookieAuthenticationDefaults.AuthenticationScheme, sessionId);
        await SessionCookie.SignInAsync(this.HttpContext, principal);

        return this.Ok(new ChangePasswordResponse("密碼變更成功，已更新安全戳記並廢止其他歷史登入會話。"));
    }

    [HttpPost("password/set-code")]
    [EnableRateLimiting(RateLimitingPolicies.Login)]
    [Authorize(Policy = "FirstPartyOnly")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> SendSetPasswordCode(CancellationToken cancellationToken)
    {
        var result = await setPasswordHandler.SendCodeAsync(this.CurrentMemberId(), cancellationToken);
        switch (result.Outcome)
        {
            case SetPasswordOutcome.Ok:
                return this.NoContent();
            case SetPasswordOutcome.AlreadySet:
                return this.Problem(type: "https://auth.1111.com.tw/errors/password-already-set", title: "已設定過密碼，請改用變更密碼", statusCode: StatusCodes.Status409Conflict);
            case SetPasswordOutcome.EmailNotVerified:
                return this.Problem(type: "https://auth.1111.com.tw/errors/email-not-verified", title: "Email 尚未驗證，無法寄送驗證碼", statusCode: StatusCodes.Status400BadRequest);
            case SetPasswordOutcome.RateLimited:
                this.Response.Headers.RetryAfter = result.RetryAfterSeconds.ToString();
                return this.Problem(type: "https://auth.1111.com.tw/errors/email-otp-rate-limited", title: "驗證碼每分鐘最多寄送 1 封，請稍後再試", statusCode: StatusCodes.Status429TooManyRequests);
            default:
                return this.Problem(type: "https://auth.1111.com.tw/errors/unauthorized", title: "未登入或會話已逾期", statusCode: StatusCodes.Status401Unauthorized);
        }
    }

    [HttpPost("password/set")]
    [EnableRateLimiting(RateLimitingPolicies.Login)]
    [Authorize(Policy = "FirstPartyOnly")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SetPassword(SetPasswordRequest request, CancellationToken cancellationToken)
    {
        var validationResult = await setPasswordValidator.ValidateAsync(request, cancellationToken);
        if (!validationResult.IsValid)
        {
            return this.ToValidationProblem(validationResult, "請求參數驗證失敗");
        }

        var sessionId = Guid.TryParse(this.User.FindFirst(SessionClaimTypes.ClaimType)?.Value, out var parsedSessionId)
            ? parsedSessionId
            : throw new InvalidOperationException("已驗證的 Session Cookie 缺少 Session 識別碼。");
        var result = await setPasswordHandler.SetAsync(this.CurrentMemberId(), sessionId, new SetPasswordRequestData(request.Code, request.NewPassword), cancellationToken);
        switch (result.Outcome)
        {
            case SetPasswordOutcome.Ok:
                // 重新發行目前這台的 Session Cookie（帶新的 Security Stamp），其他裝置的舊 Cookie 下次請求即失效。
                await SessionCookie.SignInAsync(this.HttpContext, MemberClaimsFactory.Build(result.Member!, CookieAuthenticationDefaults.AuthenticationScheme, sessionId));
                return this.NoContent();
            case SetPasswordOutcome.AlreadySet:
                return this.Problem(type: "https://auth.1111.com.tw/errors/password-already-set", title: "已設定過密碼，請改用變更密碼", statusCode: StatusCodes.Status409Conflict);
            case SetPasswordOutcome.InvalidCode:
            case SetPasswordOutcome.EmailNotVerified:
                return this.Problem(type: "https://auth.1111.com.tw/errors/invalid-verification-code", title: "驗證碼無效、已過期或已使用", statusCode: StatusCodes.Status400BadRequest);
            default:
                return this.Problem(type: "https://auth.1111.com.tw/errors/unauthorized", title: "未登入或會話已逾期", statusCode: StatusCodes.Status401Unauthorized);
        }
    }

    [HttpGet("password/status")]
    [AllowWithoutTwoFactor]
    [Authorize(Policy = "FirstPartyOnly")]
    [ProducesResponseType(typeof(PasswordStatusResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPasswordStatus([FromServices] IMemberRepository memberRepository, [FromServices] TimeProvider timeProvider, [FromServices] PasswordExpiryGuard expiryGuard, CancellationToken cancellationToken)
    {
        var member = await memberRepository.FindByIdAsync(this.CurrentMemberId(), cancellationToken);
        if (member is null)
        {
            return this.MemberNotFoundProblem();
        }

        var expiresAt = PasswordPolicy.ExpiresAt(member);
        var now = timeProvider.GetUtcNow();
        return this.Ok(new PasswordStatusResponse(
            expiresAt is not null,
            expiresAt,
            PasswordPolicy.IsExpiringSoon(expiresAt, now),
            PasswordPolicy.IsExpired(expiresAt, now),
            await expiryGuard.IsRestrictedAsync(this.User, cancellationToken)));
    }

    [HttpGet("two-factor")]
    [AllowWithoutTwoFactor]
    [Authorize(Policy = "FirstPartyOnly")]
    [ProducesResponseType(typeof(TwoFactorStatusResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetTwoFactorStatus(CancellationToken cancellationToken) =>
        this.Ok(await twoFactorHandler.StatusAsync(this.CurrentMemberId(), cancellationToken));

    [HttpPost("two-factor/totp/setup")]
    [AllowWithoutTwoFactor]
    [BlockWhenPasswordExpired]
    [EnableRateLimiting(RateLimitingPolicies.Login)]
    [Authorize(Policy = "FirstPartyOnly")]
    [ProducesResponseType(typeof(TotpSetupResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> SetupTotp(TotpSetupRequest request, CancellationToken cancellationToken)
    {
        var validation = await totpSetupValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return this.ToValidationProblem(validation, "請求參數驗證失敗");
        }

        var result = await twoFactorHandler.SetupAsync(this.CurrentMemberId(), request.CurrentPassword, cancellationToken);
        return result.Outcome == TwoFactorOutcome.Success ? this.Ok(result.Value) : this.TwoFactorProblem(result.Outcome);
    }

    [HttpPost("two-factor/totp/enable")]
    [AllowWithoutTwoFactor]
    [BlockWhenPasswordExpired]
    [Authorize(Policy = "FirstPartyOnly")]
    [ProducesResponseType(typeof(RecoveryCodesResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> EnableTotp(TotpCodeRequest request, CancellationToken cancellationToken)
    {
        var validation = await totpCodeValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return this.ToValidationProblem(validation, "請求參數驗證失敗");
        }

        var result = await twoFactorHandler.EnableAsync(this.CurrentMemberId(), request.Code, cancellationToken);
        return result.Outcome == TwoFactorOutcome.Success ? this.Ok(result.Value) : this.TwoFactorProblem(result.Outcome);
    }

    [HttpPost("two-factor/email-otp/send")]
    [AllowWithoutTwoFactor]
    [BlockWhenPasswordExpired]
    [EnableRateLimiting(RateLimitingPolicies.Login)]
    [Authorize(Policy = "FirstPartyOnly")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> SendEmailOtp(EmailOtpSendRequest request, CancellationToken cancellationToken)
    {
        var validation = await emailOtpSendValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return this.ToValidationProblem(validation, "請求參數驗證失敗");
        }

        var result = await twoFactorHandler.SendEmailOtpAsync(this.CurrentMemberId(), request.CurrentPassword, request.Purpose, cancellationToken);
        if (result.Outcome == TwoFactorOutcome.RateLimited)
        {
            this.Response.Headers.RetryAfter = result.Value.ToString();
            return this.Problem(type: "https://auth.1111.com.tw/errors/email-otp-rate-limited", title: "Email 驗證碼每分鐘最多寄送 1 封，請稍後再試", statusCode: StatusCodes.Status429TooManyRequests);
        }

        return result.Outcome == TwoFactorOutcome.Success ? this.NoContent() : this.TwoFactorProblem(result.Outcome);
    }

    [HttpPost("two-factor/email-otp/enable")]
    [AllowWithoutTwoFactor]
    [BlockWhenPasswordExpired]
    [Authorize(Policy = "FirstPartyOnly")]
    [ProducesResponseType(typeof(RecoveryCodesResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> EnableEmailOtp(EmailOtpCodeRequest request, CancellationToken cancellationToken)
    {
        var validation = await emailOtpCodeValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return this.ToValidationProblem(validation, "請求參數驗證失敗");
        }

        var result = await twoFactorHandler.EnableEmailOtpAsync(this.CurrentMemberId(), request.Code, cancellationToken);
        return result.Outcome == TwoFactorOutcome.Success ? this.Ok(result.Value) : this.TwoFactorProblem(result.Outcome);
    }

    [HttpPost("two-factor/email-otp/disable")]
    [BlockWhenPasswordExpired]
    [EnableRateLimiting(RateLimitingPolicies.Login)]
    [Authorize(Policy = "FirstPartyOnly")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> DisableEmailOtp(SecondFactorRequest request, CancellationToken cancellationToken)
    {
        var validation = await secondFactorValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return this.ToValidationProblem(validation, "請求參數驗證失敗");
        }

        var result = await twoFactorHandler.DisableEmailOtpAsync(this.CurrentMemberId(), request, cancellationToken);
        return result.Outcome == TwoFactorOutcome.Success ? this.NoContent() : this.TwoFactorProblem(result.Outcome);
    }

    [HttpPost("two-factor/recovery-codes")]
    [BlockWhenPasswordExpired]
    [EnableRateLimiting(RateLimitingPolicies.Login)]
    [Authorize(Policy = "FirstPartyOnly")]
    [ProducesResponseType(typeof(RecoveryCodesResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> RegenerateRecoveryCodes(SecondFactorRequest request, CancellationToken cancellationToken)
    {
        var validation = await secondFactorValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return this.ToValidationProblem(validation, "請求參數驗證失敗");
        }

        var result = await twoFactorHandler.RegenerateRecoveryCodesAsync(this.CurrentMemberId(), request, cancellationToken);
        return result.Outcome == TwoFactorOutcome.Success ? this.Ok(result.Value) : this.TwoFactorProblem(result.Outcome);
    }

    [HttpPost("two-factor/disable")]
    [BlockWhenPasswordExpired]
    [EnableRateLimiting(RateLimitingPolicies.Login)]
    [Authorize(Policy = "FirstPartyOnly")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> DisableTwoFactor(SecondFactorRequest request, CancellationToken cancellationToken)
    {
        var validation = await secondFactorValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return this.ToValidationProblem(validation, "請求參數驗證失敗");
        }

        var result = await twoFactorHandler.DisableAsync(this.CurrentMemberId(), request, cancellationToken);
        return result.Outcome == TwoFactorOutcome.Success ? this.NoContent() : this.TwoFactorProblem(result.Outcome);
    }

    private IActionResult TwoFactorProblem(TwoFactorOutcome outcome) => outcome switch
    {
        TwoFactorOutcome.InvalidPassword => this.Problem(type: "https://auth.1111.com.tw/errors/invalid-credentials", title: "目前密碼不正確", statusCode: StatusCodes.Status401Unauthorized),
        TwoFactorOutcome.MemberNotActive => this.Problem(type: "https://auth.1111.com.tw/errors/member-not-active", title: "會員狀態非啟用，無法設定二階段驗證", statusCode: StatusCodes.Status409Conflict),
        TwoFactorOutcome.AlreadyEnabled => this.Problem(type: "https://auth.1111.com.tw/errors/two-factor-already-enabled", title: "已啟用二階段驗證", statusCode: StatusCodes.Status409Conflict),
        TwoFactorOutcome.Mandatory => this.Problem(type: "https://auth.1111.com.tw/errors/two-factor-mandatory", title: "超級管理員不可解除最後一種二階段驗證", statusCode: StatusCodes.Status409Conflict),
        TwoFactorOutcome.NotEnabled => this.Problem(type: "https://auth.1111.com.tw/errors/two-factor-not-enabled", title: "尚未啟用二階段驗證", statusCode: StatusCodes.Status409Conflict),
        TwoFactorOutcome.SetupNotStarted => this.Problem(type: "https://auth.1111.com.tw/errors/two-factor-setup-not-started", title: "沒有可用的待啟用設定，請重新開始綁定", statusCode: StatusCodes.Status409Conflict),
        TwoFactorOutcome.InvalidCode => this.Problem(type: "https://auth.1111.com.tw/errors/invalid-two-factor-code", title: "驗證碼不正確", statusCode: StatusCodes.Status400BadRequest),
        _ => throw new InvalidOperationException($"未知的結果: {outcome}"),
    };

    [HttpPut("phone")]
    [BlockWhenPasswordExpired]
    [EnableRateLimiting(RateLimitingPolicies.Login)]
    [Authorize(Policy = "FirstPartyOnly")]
    [ProducesResponseType(typeof(ChangePhoneResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ChangePhone(ChangePhoneRequest request, CancellationToken cancellationToken)
    {
        var validationResult = await changePhoneValidator.ValidateAsync(request, cancellationToken);
        if (!validationResult.IsValid)
        {
            return this.ToValidationProblem(validationResult, "請求參數驗證失敗");
        }

        var result = await changePhoneHandler.HandleAsync(this.CurrentMemberId(), request, cancellationToken);
        return result.Outcome switch
        {
            ChangePhoneOutcome.Changed => this.Ok(result.Response),
            ChangePhoneOutcome.InvalidPassword => this.Problem(
                type: "https://auth.1111.com.tw/errors/invalid-credentials",
                title: "目前密碼不正確",
                statusCode: StatusCodes.Status401Unauthorized),
            ChangePhoneOutcome.MemberNotActive => this.Problem(
                type: "https://auth.1111.com.tw/errors/member-not-active",
                title: "會員狀態非啟用，無法變更手機",
                statusCode: StatusCodes.Status409Conflict),
            ChangePhoneOutcome.PhoneUnchanged => this.Problem(
                type: "https://auth.1111.com.tw/errors/phone-unchanged",
                title: "新手機與目前手機相同",
                statusCode: StatusCodes.Status400BadRequest),
            ChangePhoneOutcome.PhoneAlreadyBound => this.Problem(
                type: "https://auth.1111.com.tw/errors/phone-already-bound",
                title: "此手機號碼已被其他會員帳號綁定",
                detail: result.Detail,
                statusCode: StatusCodes.Status409Conflict),
            ChangePhoneOutcome.CodeExpired => this.Problem(
                type: "https://auth.1111.com.tw/errors/sms-otp-expired",
                title: "驗證碼已過期",
                detail: result.Detail,
                statusCode: StatusCodes.Status400BadRequest),
            ChangePhoneOutcome.MaxAttemptsReached => this.Problem(
                type: "https://auth.1111.com.tw/errors/sms-otp-max-attempts",
                title: "驗證碼嘗試次數已達上限，請重新發送",
                detail: result.Detail,
                statusCode: StatusCodes.Status400BadRequest),
            _ => this.Problem(
                type: "https://auth.1111.com.tw/errors/invalid-sms-otp",
                title: "驗證碼錯誤",
                detail: result.Detail,
                statusCode: StatusCodes.Status400BadRequest),
        };
    }

    [HttpPost("email-change")]
    [BlockWhenPasswordExpired]
    [EnableRateLimiting(RateLimitingPolicies.Login)]
    [Authorize(Policy = "FirstPartyOnly")]
    [ProducesResponseType(typeof(RequestEmailChangeResponse), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> RequestEmailChange(RequestEmailChangeRequest request, CancellationToken cancellationToken)
    {
        var validationResult = await requestEmailChangeValidator.ValidateAsync(request, cancellationToken);
        if (!validationResult.IsValid)
        {
            return this.ToValidationProblem(validationResult, "請求參數驗證失敗");
        }

        var outcome = await emailChangeHandler.RequestAsync(this.CurrentMemberId(), this.CurrentSessionId(), request, cancellationToken);
        switch (outcome)
        {
            case RequestEmailChangeOutcome.Accepted:
                return this.Accepted(new RequestEmailChangeResponse("已寄出確認信到新 Email，點擊信中連結後才會變更。"));
            case RequestEmailChangeOutcome.RateLimited:
                this.Response.Headers.RetryAfter = "60";
                return this.Problem(
                    type: "https://auth.1111.com.tw/errors/too-many-requests",
                    title: "申請過於頻繁，請稍後再試",
                    statusCode: StatusCodes.Status429TooManyRequests);
            default:
                return outcome switch
                {
                    RequestEmailChangeOutcome.InvalidPassword => this.Problem(
                        type: "https://auth.1111.com.tw/errors/invalid-credentials",
                        title: "目前密碼不正確",
                        statusCode: StatusCodes.Status401Unauthorized),
                    RequestEmailChangeOutcome.SecondFactorRequired => this.Problem(
                        type: "https://auth.1111.com.tw/errors/two-factor-required",
                        title: "已啟用二階段驗證，變更 Email 需附上第二因子",
                        statusCode: StatusCodes.Status400BadRequest),
                    RequestEmailChangeOutcome.InvalidSecondFactor => this.Problem(
                        type: "https://auth.1111.com.tw/errors/invalid-two-factor-code",
                        title: "驗證碼不正確",
                        statusCode: StatusCodes.Status400BadRequest),
                    RequestEmailChangeOutcome.MemberNotActive => this.Problem(
                        type: "https://auth.1111.com.tw/errors/member-not-active",
                        title: "會員狀態非啟用，無法變更 Email",
                        statusCode: StatusCodes.Status409Conflict),
                    RequestEmailChangeOutcome.EmailUnchanged => this.Problem(
                        type: "https://auth.1111.com.tw/errors/email-unchanged",
                        title: "新 Email 與目前 Email 相同",
                        statusCode: StatusCodes.Status400BadRequest),
                    RequestEmailChangeOutcome.EmployeeAccountNotAllowed => this.Problem(
                        type: "https://auth.1111.com.tw/errors/employee-account-not-allowed",
                        title: "員工帳號不可自行變更 Email，請洽管理員",
                        statusCode: StatusCodes.Status403Forbidden),
                    RequestEmailChangeOutcome.EmailInUse => this.Problem(
                        type: "https://auth.1111.com.tw/errors/email-already-in-use",
                        title: "此 Email 已被其他會員使用",
                        statusCode: StatusCodes.Status409Conflict),
                    _ => throw new InvalidOperationException($"未知的結果: {outcome}"),
                };
        }
    }

    [HttpPost("email/verification")]
    [Authorize(Policy = "FirstPartyOnly")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> SendEmployeeEmailVerification(
        [FromServices] EmployeeEmailVerificationHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.SendAsync(this.CurrentMemberId(), cancellationToken);
        if (result.Outcome == EmployeeEmailVerificationOutcome.TooManyRequests && result.RetryAfterSeconds is { } retryAfter)
        {
            this.Response.Headers.RetryAfter = retryAfter.ToString();
        }

        return result.Outcome switch
        {
            EmployeeEmailVerificationOutcome.Success => this.NoContent(),
            EmployeeEmailVerificationOutcome.MemberNotFound => this.MemberNotFoundProblem(),
            EmployeeEmailVerificationOutcome.NotEmployee => this.Problem(
                type: "https://auth.1111.com.tw/errors/employee-account-required",
                title: "此端點僅限員工帳號使用",
                statusCode: StatusCodes.Status403Forbidden),
            EmployeeEmailVerificationOutcome.AlreadyVerified => this.Problem(
                type: "https://auth.1111.com.tw/errors/email-already-verified",
                title: "員工信箱已完成驗證",
                statusCode: StatusCodes.Status409Conflict),
            EmployeeEmailVerificationOutcome.TooManyRequests => this.Problem(
                type: "https://auth.1111.com.tw/errors/too-many-requests",
                title: "驗證信寄送過於頻繁，請稍後再試",
                statusCode: StatusCodes.Status429TooManyRequests),
            _ => throw new InvalidOperationException($"未知的結果: {result.Outcome}"),
        };
    }

    [HttpPost("sessions/logout-all")]
    [EnableRateLimiting(RateLimitingPolicies.Login)]
    [Authorize(Policy = "FirstPartyOnly")]
    [ProducesResponseType(typeof(LogoutAllDevicesResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> LogoutAllDevices(LogoutAllDevicesRequest request, CancellationToken cancellationToken)
    {
        var validationResult = await logoutAllDevicesValidator.ValidateAsync(request, cancellationToken);
        if (!validationResult.IsValid)
        {
            return this.ToValidationProblem(validationResult, "請求參數驗證失敗");
        }

        var sessionId = Guid.TryParse(this.User.FindFirst(SessionClaimTypes.ClaimType)?.Value, out var parsedSessionId)
            ? parsedSessionId
            : throw new InvalidOperationException("已驗證的 Session Cookie 缺少 Session 識別碼。");
        var succeeded = await logoutAllDevicesHandler.HandleAsync(this.CurrentMemberId(), sessionId, request, cancellationToken);
        if (!succeeded)
        {
            return this.Problem(
                type: "https://auth.1111.com.tw/errors/invalid-credentials",
                title: "目前密碼不正確",
                statusCode: StatusCodes.Status401Unauthorized);
        }

        return this.Ok(new LogoutAllDevicesResponse("已登出其他所有裝置。"));
    }

    [HttpGet("sessions")]
    [Authorize(Policy = "FirstPartyOnly")]
    [ProducesResponseType(typeof(SessionListResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> ListSessions(CancellationToken cancellationToken) =>
        this.Ok(await sessionDevicesHandler.ListAsync(this.CurrentMemberId(), this.CurrentSessionId(), cancellationToken));

    [HttpDelete("sessions/{sessionId:guid}")]
    [Authorize(Policy = "FirstPartyOnly")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RevokeSession(Guid sessionId, CancellationToken cancellationToken)
    {
        var outcome = await sessionDevicesHandler.RevokeAsync(this.CurrentMemberId(), this.CurrentSessionId(), sessionId, cancellationToken);
        return outcome switch
        {
            RevokeSessionOutcome.Revoked => this.NoContent(),
            RevokeSessionOutcome.IsCurrentSession => this.Problem(
                type: "https://auth.1111.com.tw/errors/cannot-revoke-current-session",
                title: "不可登出目前這台裝置，請改用登出",
                statusCode: StatusCodes.Status400BadRequest),
            _ => this.Problem(
                type: "https://auth.1111.com.tw/errors/session-not-found",
                title: "查無該裝置",
                statusCode: StatusCodes.Status404NotFound),
        };
    }

    [HttpGet("login-attempts")]
    [Authorize(Policy = "FirstPartyOnly")]
    [ProducesResponseType(typeof(LoginAttemptListResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> ListLoginAttempts(CancellationToken cancellationToken) =>
        this.Ok(await listLoginAttemptsHandler.HandleAsync(this.CurrentMemberId(), cancellationToken));

    [HttpGet("connected-apps")]
    [Authorize(Policy = "FirstPartyOnly")]
    [ProducesResponseType(typeof(ConnectedAppListResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> ListConnectedApps(CancellationToken cancellationToken)
    {
        var memberId = this.CurrentMemberId();
        var response = await listConnectedAppsHandler.HandleAsync(memberId, cancellationToken);
        return this.Ok(response);
    }

    [HttpDelete("connected-apps/{appId:guid}")]
    [Authorize(Policy = "FirstPartyOnly")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RevokeConnectedApp(Guid appId, CancellationToken cancellationToken)
    {
        var memberId = this.CurrentMemberId();
        var outcome = await revokeConnectedAppHandler.HandleAsync(memberId, appId, cancellationToken);
        if (outcome == RevokeConnectedAppOutcome.NotFound)
        {
            return this.Problem(
                type: "https://auth.1111.com.tw/errors/connected-app-not-found",
                title: "查無該已連結應用程式授權紀錄",
                statusCode: StatusCodes.Status404NotFound);
        }

        return this.NoContent();
    }

    [HttpDelete("connected-apps/{appId:guid}/fields/{field}")]
    [Authorize(Policy = "FirstPartyOnly")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RevokeConnectedAppField(Guid appId, string field, CancellationToken cancellationToken)
    {
        if (!IdentityApi.OAuth.FieldConsentService.IsValidField(field))
        {
            return this.Problem(
                type: "https://auth.1111.com.tw/errors/invalid-field",
                title: "無效的會員資料欄位代碼",
                statusCode: StatusCodes.Status400BadRequest);
        }

        var outcome = await connectedAppRepository.RevokeOptionalFieldAsync(appId, this.CurrentMemberId(), field, cancellationToken);
        return outcome switch
        {
            RevokeFieldOutcome.Success => this.NoContent(),
            RevokeFieldOutcome.RequiredFieldCannotBeRevoked => this.Problem(
                type: "https://auth.1111.com.tw/errors/required-field-cannot-be-revoked",
                title: "必要欄位不可單獨收回，請透過解除整個應用程式連結來收回",
                statusCode: StatusCodes.Status400BadRequest),
            _ => this.Problem(
                type: "https://auth.1111.com.tw/errors/connected-app-not-found",
                title: "查無該已連結應用程式或欄位授權紀錄",
                statusCode: StatusCodes.Status404NotFound),
        };
    }

    private Guid CurrentMemberId()
    {
        var memberIdText = this.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? this.User.FindFirstValue("sub");
        return Guid.TryParse(memberIdText, out var id) ? id : Guid.Empty;
    }

    // FirstPartyOnly 保證是 Cookie 驗證，Cookie 一定帶 Session 識別碼（缺少者已在驗證時被拒）。
    private Guid CurrentSessionId() =>
        Guid.TryParse(this.User.FindFirstValue(SessionClaimTypes.ClaimType), out var id)
            ? id
            : throw new InvalidOperationException("已驗證的 Session Cookie 缺少 Session 識別碼。");

    private ObjectResult MemberNotFoundProblem()
    {
        return this.Problem(
            type: "https://auth.1111.com.tw/errors/member-not-found",
            title: "查無此會員資料",
            statusCode: StatusCodes.Status404NotFound);
    }
}

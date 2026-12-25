using IdentityApi.Repositories;
using IdentityApi.Entities;
using System.Diagnostics;
using FluentValidation;
using FluentValidation.Results;
using IdentityApi.Contracts;
using IdentityApi.Handlers;
using IdentityApi.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.RateLimiting;

namespace IdentityApi.Controllers;

[ApiController]
[Route("api/v1/auth")]
public class AuthController(
    RegisterMemberHandler registerMemberHandler,
    CompleteRegistrationHandler completeRegistrationHandler,
    VerifyEmailHandler verifyEmailHandler,
    EmailChangeHandler emailChangeHandler,
    LoginHandler loginHandler,
    LoginTwoFactorHandler loginTwoFactorHandler,
    IValidator<TwoFactorLoginRequest> twoFactorLoginValidator,
    IValidator<EmailOtpLoginSendRequest> emailOtpLoginSendValidator,
    ForgotPasswordHandler forgotPasswordHandler,
    ResetPasswordHandler resetPasswordHandler,
    IValidator<RegisterRequest> registerValidator,
    IValidator<CompleteRegistrationRequest> completeRegistrationValidator,
    IValidator<VerifyEmailRequest> verifyEmailValidator,
    IValidator<LoginRequest> loginValidator,
    IValidator<ForgotPasswordRequest> forgotPasswordValidator,
    IValidator<ResetPasswordRequest> resetPasswordValidator,
    SendSmsOtpHandler sendSmsOtpHandler,
    VerifyPhoneHandler verifyPhoneHandler,
    IValidator<SendSmsOtpRequest> sendSmsOtpValidator,
    IValidator<VerifyPhoneRequest> verifyPhoneValidator,
    SessionStore sessionStore,
    LoginAttemptRecorder loginAttemptRecorder,
    TimeProvider timeProvider,
    ExpiredPasswordHandler expiredPasswordHandler,
    IValidator<ExpiredPasswordRequest> expiredPasswordValidator,
    IMemberRepository memberRepository) : IdentityApiControllerBase
{
    private const string RegisterAcceptedMessage = "請到信箱收信，依信中說明完成下一步。";
    private const string ForgotPasswordAcceptedMessage = "若該信箱已在平台註冊，系統將寄出重設密碼說明信件，請於 15 分鐘內完成重設。";
    private static readonly TimeSpan MinimumAuthDuration = TimeSpan.FromMilliseconds(500);

    [HttpPost("register")]
    [EnableRateLimiting(RateLimitingPolicies.PublicAuth)]
    [ProducesResponseType(typeof(RegisterResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Register(RegisterRequest request, CancellationToken cancellationToken)
    {
        var validationResult = await registerValidator.ValidateAsync(request, cancellationToken);
        if (!validationResult.IsValid)
        {
            return this.ToValidationProblem(validationResult, "請求參數驗證失敗");
        }

        var startedAt = Stopwatch.GetTimestamp();
        await registerMemberHandler.RegisterAsync(request, cancellationToken);

        var remaining = MinimumAuthDuration - Stopwatch.GetElapsedTime(startedAt);
        if (remaining > TimeSpan.Zero)
        {
            await Task.Delay(remaining, cancellationToken);
        }

        return this.Ok(new RegisterResponse(RegisterAcceptedMessage));
    }

    [HttpPost("register/complete")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitingPolicies.PublicAuth)]
    [ProducesResponseType(typeof(CompleteRegistrationResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status410Gone)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> CompleteRegistration(CompleteRegistrationRequest request, CancellationToken cancellationToken)
    {
        var validationResult = await completeRegistrationValidator.ValidateAsync(request, cancellationToken);
        if (!validationResult.IsValid)
        {
            return this.ToValidationProblem(validationResult, "請求參數驗證失敗");
        }

        var result = await completeRegistrationHandler.CompleteAsync(request, cancellationToken);
        return result.Outcome switch
        {
            CompleteRegistrationOutcome.Completed => this.StatusCode(StatusCodes.Status201Created, result.Response),
            CompleteRegistrationOutcome.TokenNotFound => this.Problem(
                type: "https://auth.1111.com.tw/errors/verification-token-not-found",
                title: "查無此驗證權杖",
                statusCode: StatusCodes.Status404NotFound),
            CompleteRegistrationOutcome.EmailAlreadyActive => this.Problem(
                type: "https://auth.1111.com.tw/errors/email-already-active",
                title: "此 Email 已被使用，無法重複註冊",
                statusCode: StatusCodes.Status409Conflict),
            _ => this.Problem(
                type: "https://auth.1111.com.tw/errors/verification-token-expired",
                title: "驗證權杖已過期或已遭使用",
                statusCode: StatusCodes.Status410Gone),
        };
    }

    [HttpPost("confirm-email-change")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitingPolicies.PublicAuth)]
    [ProducesResponseType(typeof(ConfirmEmailChangeResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status410Gone)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ConfirmEmailChange(VerifyEmailRequest request, CancellationToken cancellationToken)
    {
        var validationResult = await verifyEmailValidator.ValidateAsync(request, cancellationToken);
        if (!validationResult.IsValid)
        {
            return this.ToValidationProblem(validationResult, "驗證權杖格式錯誤");
        }

        var (outcome, response) = await emailChangeHandler.ConfirmAsync(request.VerificationToken, cancellationToken);
        return outcome switch
        {
            ConfirmEmailChangeOutcome.Confirmed => this.Ok(response),
            ConfirmEmailChangeOutcome.TokenNotFound => this.Problem(
                type: "https://auth.1111.com.tw/errors/verification-token-not-found",
                title: "查無此驗證權杖",
                statusCode: StatusCodes.Status404NotFound),
            ConfirmEmailChangeOutcome.TokenExpiredOrUsed => this.Problem(
                type: "https://auth.1111.com.tw/errors/verification-token-expired",
                title: "驗證權杖已過期或已遭使用",
                statusCode: StatusCodes.Status410Gone),
            ConfirmEmailChangeOutcome.MemberNotActive => this.Problem(
                type: "https://auth.1111.com.tw/errors/member-not-active",
                title: "會員狀態非啟用，無法變更 Email",
                statusCode: StatusCodes.Status409Conflict),
            ConfirmEmailChangeOutcome.EmailInUse => this.Problem(
                type: "https://auth.1111.com.tw/errors/email-already-in-use",
                title: "此 Email 已被其他會員使用",
                statusCode: StatusCodes.Status409Conflict),
            _ => throw new InvalidOperationException($"未知的結果: {outcome}"),
        };
    }

    [HttpPost("verify-email")]
    [EnableRateLimiting(RateLimitingPolicies.PublicAuth)]
    [ProducesResponseType(typeof(VerifyEmailResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status410Gone)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> VerifyEmail(VerifyEmailRequest request, CancellationToken cancellationToken)
    {
        var validationResult = await verifyEmailValidator.ValidateAsync(request, cancellationToken);
        if (!validationResult.IsValid)
        {
            return this.ToValidationProblem(validationResult, "驗證權杖格式錯誤");
        }

        var result = await verifyEmailHandler.VerifyAsync(request, cancellationToken);
        return result.Outcome switch
        {
            VerifyEmailOutcome.Verified => this.Ok(result.Response),
            VerifyEmailOutcome.TokenNotFound => this.Problem(
                type: "https://auth.1111.com.tw/errors/verification-token-not-found",
                title: "查無此驗證權杖",
                statusCode: StatusCodes.Status404NotFound),
            VerifyEmailOutcome.MemberNotPending => this.Problem(
                type: "https://auth.1111.com.tw/errors/member-not-pending",
                title: "會員目前狀態不允許進行信箱驗證",
                statusCode: StatusCodes.Status409Conflict),
            _ => this.Problem(
                type: "https://auth.1111.com.tw/errors/verification-token-expired",
                title: "驗證權杖已過期或已遭使用",
                statusCode: StatusCodes.Status410Gone),
        };
    }

    [HttpPost("login")]
    [EnableRateLimiting(RateLimitingPolicies.Login)]
    [ProducesResponseType(typeof(LoginResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(TwoFactorChallengeResponse), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Login(LoginRequest request, CancellationToken cancellationToken)
    {
        var validationResult = await loginValidator.ValidateAsync(request, cancellationToken);
        if (!validationResult.IsValid)
        {
            return this.ToValidationProblem(validationResult, "請求參數驗證失敗");
        }

        var result = await loginHandler.LoginAsync(request, this.Request.Cookies[TrustedDeviceCookie.Name], cancellationToken);
        if (result.Outcome == LoginOutcome.InvalidCredentials)
        {
            return this.Problem(
                type: "https://auth.1111.com.tw/errors/invalid-credentials",
                title: "Email 或密碼不正確。剛註冊請先收驗證信",
                statusCode: StatusCodes.Status401Unauthorized);
        }

        if (result.Outcome == LoginOutcome.MemberSuspended)
        {
            return this.Problem(
                type: "https://auth.1111.com.tw/errors/member-suspended",
                title: "會員帳號已被停權",
                statusCode: StatusCodes.Status403Forbidden);
        }

        if (result.Outcome == LoginOutcome.PasswordExpired)
        {
            return this.PasswordExpiredProblem(result.ChangeToken!, result.Response!.ReturnUrl, result.Trigger);
        }

        if (result.Outcome == LoginOutcome.TwoFactorRequired)
        {
            return new ObjectResult(result.Challenge) { StatusCode = StatusCodes.Status202Accepted };
        }

        var sessionId = await sessionStore.CreateAsync(result.Member!.Id, SessionAuthMethods.Password, cancellationToken);
        var principal = MemberClaimsFactory.Build(result.Member!, CookieAuthenticationDefaults.AuthenticationScheme, sessionId);
        await SessionCookie.SignInAsync(this.HttpContext, principal);
        await loginAttemptRecorder.RecordAsync(result.Member!.Id, null, sessionId, cancellationToken, result.ViaTrustedDevice ? "trusted-device" : "password");

        return this.Ok(result.Response);
    }

    [HttpPost("login/two-factor/email-otp")]
    [EnableRateLimiting(RateLimitingPolicies.Login)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> SendLoginEmailOtp(EmailOtpLoginSendRequest request, CancellationToken cancellationToken)
    {
        var validationResult = await emailOtpLoginSendValidator.ValidateAsync(request, cancellationToken);
        if (!validationResult.IsValid)
        {
            return this.ToValidationProblem(validationResult, "請求參數驗證失敗");
        }

        var result = await loginTwoFactorHandler.SendEmailOtpAsync(request.ChallengeToken, cancellationToken);
        switch (result.Outcome)
        {
            case LoginTwoFactorOutcome.Success:
                return this.NoContent();
            case LoginTwoFactorOutcome.InvalidChallenge:
                return this.Problem(
                    type: "https://auth.1111.com.tw/errors/two-factor-challenge-invalid",
                    title: "登入票證無效或已逾時，請重新輸入密碼",
                    statusCode: StatusCodes.Status401Unauthorized);
            case LoginTwoFactorOutcome.EmailOtpNotEnabled:
                return this.Problem(
                    type: "https://auth.1111.com.tw/errors/two-factor-not-enabled",
                    title: "尚未綁定 Email 驗證碼",
                    statusCode: StatusCodes.Status409Conflict);
            default:
                this.Response.Headers.RetryAfter = result.RetryAfterSeconds.ToString();
                return this.Problem(
                    type: "https://auth.1111.com.tw/errors/email-otp-rate-limited",
                    title: "Email 驗證碼每分鐘最多寄送 1 封，請稍後再試",
                    statusCode: StatusCodes.Status429TooManyRequests);
        }
    }

    [HttpPost("login/two-factor")]
    [EnableRateLimiting(RateLimitingPolicies.Login)]
    [ProducesResponseType(typeof(LoginResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> LoginTwoFactor(TwoFactorLoginRequest request, CancellationToken cancellationToken)
    {
        var validationResult = await twoFactorLoginValidator.ValidateAsync(request, cancellationToken);
        if (!validationResult.IsValid)
        {
            return this.ToValidationProblem(validationResult, "請求參數驗證失敗");
        }

        var result = await loginTwoFactorHandler.CompleteAsync(request, cancellationToken);
        switch (result.Outcome)
        {
            case LoginTwoFactorOutcome.InvalidChallenge:
                return this.Problem(
                    type: "https://auth.1111.com.tw/errors/two-factor-challenge-invalid",
                    title: "登入票證無效或已逾時，請重新輸入密碼",
                    statusCode: StatusCodes.Status401Unauthorized);
            case LoginTwoFactorOutcome.InvalidCode:
                return this.Problem(
                    type: "https://auth.1111.com.tw/errors/invalid-two-factor-code",
                    title: "驗證碼或復原碼不正確",
                    statusCode: StatusCodes.Status400BadRequest);
            case LoginTwoFactorOutcome.PasswordExpired:
                return this.PasswordExpiredProblem(result.ChangeToken!, result.Response!.ReturnUrl, result.Trigger);
        }

        var sessionId = await sessionStore.CreateAsync(result.Member!.Id, result.ViaSocial ? SessionAuthMethods.Social : SessionAuthMethods.Password, cancellationToken);
        var principal = MemberClaimsFactory.Build(result.Member!, CookieAuthenticationDefaults.AuthenticationScheme, sessionId);
        await SessionCookie.SignInAsync(this.HttpContext, principal);
        await loginAttemptRecorder.RecordAsync(result.Member!.Id, null, sessionId, cancellationToken, LoginTwoFactorHandler.MethodName);
        if (result.TrustedDeviceToken is not null)
        {
            TrustedDeviceCookie.Append(this.HttpContext, result.TrustedDeviceToken, timeProvider.GetUtcNow() + TrustedDeviceCookie.Lifetime);
        }

        return this.Ok(result.Response);
    }

    [HttpPost("logout")]
    [AllowWithoutTwoFactor]
    [Authorize]
    [ProducesResponseType(typeof(LogoutResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        if (Guid.TryParse(this.User.FindFirst(SessionClaimTypes.ClaimType)?.Value, out var sessionId))
        {
            await sessionStore.RevokeAsync(sessionId, cancellationToken);
        }

        await this.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return this.Ok(new LogoutResponse("已成功登出並註銷會話。"));
    }

    [HttpPost("forgot-password")]
    [EnableRateLimiting(RateLimitingPolicies.PublicAuth)]
    [ProducesResponseType(typeof(ForgotPasswordResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ForgotPassword(ForgotPasswordRequest request, CancellationToken cancellationToken)
    {
        var validationResult = await forgotPasswordValidator.ValidateAsync(request, cancellationToken);
        if (!validationResult.IsValid)
        {
            return this.ToValidationProblem(validationResult, "請求參數驗證失敗");
        }

        var startedAt = Stopwatch.GetTimestamp();
        var outcome = await forgotPasswordHandler.HandleAsync(request, cancellationToken);

        // 200 與冷卻 429 都補足到固定耗時，避免以回應時間分辨帳號是否存在。
        // 放在交易結束之後，等待期間不占列鎖與連線；用真實時間（TimeProvider 在測試中是假時鐘）。
        var remaining = MinimumAuthDuration - Stopwatch.GetElapsedTime(startedAt);
        if (remaining > TimeSpan.Zero)
        {
            await Task.Delay(remaining, cancellationToken);
        }

        if (outcome == ForgotPasswordOutcome.RateLimited)
        {
            this.Response.Headers.RetryAfter = "60";
            return this.Problem(
                type: "https://auth.1111.com.tw/errors/too-many-requests",
                title: "請求頻率過高，請稍候再試",
                statusCode: StatusCodes.Status429TooManyRequests);
        }

        return this.Ok(new ForgotPasswordResponse(ForgotPasswordAcceptedMessage));
    }

    [HttpPost("reset-password")]
    [EnableRateLimiting(RateLimitingPolicies.PublicAuth)]
    [ProducesResponseType(typeof(ResetPasswordResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status410Gone)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ResetPassword(ResetPasswordRequest request, CancellationToken cancellationToken)
    {
        var validationResult = await resetPasswordValidator.ValidateAsync(request, cancellationToken);
        if (!validationResult.IsValid)
        {
            return this.ToValidationProblem(validationResult, "請求參數驗證失敗");
        }

        var outcome = await resetPasswordHandler.HandleAsync(request, cancellationToken);
        return outcome switch
        {
            ResetPasswordOutcome.Success => this.Ok(new ResetPasswordResponse(
                "密碼重設成功，所有歷史裝置之會話已立即失效，請使用新密碼重新登入。")),
            ResetPasswordOutcome.TokenNotFound => this.Problem(
                type: "https://auth.1111.com.tw/errors/verification-token-not-found",
                title: "查無此驗證權杖",
                statusCode: StatusCodes.Status404NotFound),
            _ => this.Problem(
                type: "https://auth.1111.com.tw/errors/verification-token-expired",
                title: "驗證權杖已過期或已遭使用",
                statusCode: StatusCodes.Status410Gone),
        };
    }

    // #113：以登入時取得的票證設定新密碼，成功後直接登入。
    [HttpPost("expired-password")]
    [EnableRateLimiting(RateLimitingPolicies.Login)]
    [ProducesResponseType(typeof(LoginResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> ChangeExpiredPassword(ExpiredPasswordRequest request, CancellationToken cancellationToken)
    {
        var validationResult = await expiredPasswordValidator.ValidateAsync(request, cancellationToken);
        if (!validationResult.IsValid)
        {
            return this.ToValidationProblem(validationResult, "請求參數驗證失敗");
        }

        var result = await expiredPasswordHandler.ChangeAsync(request.ChangeToken, request.CurrentPassword, request.NewPassword, cancellationToken);
        if (result.Outcome == ExpiredPasswordChangeOutcome.MissingCurrentPassword)
        {
            return this.ValidationProblem(new ValidationProblemDetails(new Dictionary<string, string[]>
            {
                ["currentPassword"] = ["請輸入目前密碼。"],
            })
            {
                Type = "https://auth.1111.com.tw/errors/validation-error",
                Title = "請求參數驗證失敗",
                Status = StatusCodes.Status400BadRequest,
            });
        }

        if (result.Outcome == ExpiredPasswordChangeOutcome.InvalidCurrentPassword)
        {
            return this.Problem(
                type: "https://auth.1111.com.tw/errors/invalid-credentials",
                title: "目前密碼不正確",
                statusCode: StatusCodes.Status401Unauthorized);
        }

        if (result.Outcome != ExpiredPasswordChangeOutcome.Success || result.Response is null)
        {
            return this.Problem(
                type: "https://auth.1111.com.tw/errors/password-change-token-invalid",
                title: "變更票證無效或已逾時，請重新登入",
                statusCode: StatusCodes.Status401Unauthorized);
        }

        var response = result.Response;
        var member = await memberRepository.FindByIdAsync(response.MemberId, cancellationToken);
        var sessionId = await sessionStore.CreateAsync(member!.Id, SessionAuthMethods.Password, cancellationToken);
        await SessionCookie.SignInAsync(this.HttpContext, MemberClaimsFactory.Build(member, CookieAuthenticationDefaults.AuthenticationScheme, sessionId));
        await loginAttemptRecorder.RecordAsync(member.Id, null, sessionId, cancellationToken);
        return this.Ok(response);
    }

    private ObjectResult PasswordExpiredProblem(string changeToken, string? returnUrl, string? trigger = null)
    {
        var problem = this.Problem(type: PasswordExpiryGuard.ErrorType, title: PasswordExpiryGuard.ErrorTitle, statusCode: StatusCodes.Status403Forbidden);
        var details = (ProblemDetails)problem.Value!;
        details.Extensions["changeToken"] = changeToken;
        details.Extensions["returnUrl"] = returnUrl;
        if (trigger is not null)
        {
            details.Extensions["details"] = new { trigger };
        }

        return problem;
    }

    [HttpPost("send-sms-otp")]
    [EnableRateLimiting(RateLimitingPolicies.PublicAuth)]
    [ProducesResponseType(typeof(SendSmsOtpResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> SendSmsOtp(SendSmsOtpRequest request, CancellationToken cancellationToken)
    {
        var validationResult = await sendSmsOtpValidator.ValidateAsync(request, cancellationToken);
        if (!validationResult.IsValid)
        {
            return this.ToValidationProblem(validationResult, "請求參數驗證失敗");
        }

        var result = await sendSmsOtpHandler.HandleAsync(request, this.HttpContext.Connection.RemoteIpAddress is { } ip ? (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString() : null, this.User.Identity?.IsAuthenticated == true && Guid.TryParse(this.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var callerId) ? callerId : null, cancellationToken);
        if (result.Outcome == SendSmsOtpOutcome.RateLimited)
        {
            this.Response.Headers.RetryAfter = result.RetryAfterSeconds.ToString();
            return this.Problem(
                type: "https://auth.1111.com.tw/errors/too-many-requests",
                title: "請求頻率過高，請稍候再試",
                statusCode: StatusCodes.Status429TooManyRequests);
        }

        if (result.Outcome == SendSmsOtpOutcome.CapacityExceeded)
        {
            this.Response.Headers.RetryAfter = result.RetryAfterSeconds.ToString();
            return this.Problem(
                type: "https://auth.1111.com.tw/errors/sms-capacity-exceeded",
                title: "簡訊發送量已達上限，請稍後再試",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        if (result.Outcome == SendSmsOtpOutcome.Busy)
        {
            this.Response.Headers.RetryAfter = result.RetryAfterSeconds.ToString();
            return this.Problem(
                type: "https://auth.1111.com.tw/errors/sms-busy",
                title: "系統忙碌中，請稍後再試",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        if (result.Outcome == SendSmsOtpOutcome.Failed)
        {
            return this.Problem(
                type: "https://auth.1111.com.tw/errors/sms-send-failed",
                title: result.Message ?? "簡訊發送失敗",
                statusCode: StatusCodes.Status500InternalServerError);
        }

        return this.Ok(new SendSmsOtpResponse(result.Message ?? "驗證碼已發送至指定手機號碼，請於 5 分鐘內完成驗證。", result.RetryAfterSeconds));
    }

    [HttpPost("verify-phone")]
    [EnableRateLimiting(RateLimitingPolicies.PublicAuth)]
    [ProducesResponseType(typeof(VerifyPhoneResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> VerifyPhone(VerifyPhoneRequest request, CancellationToken cancellationToken)
    {
        var validationResult = await verifyPhoneValidator.ValidateAsync(request, cancellationToken);
        if (!validationResult.IsValid)
        {
            return this.ToValidationProblem(validationResult, "請求參數驗證失敗");
        }

        var result = await verifyPhoneHandler.HandleAsync(request, cancellationToken);
        return result.Outcome switch
        {
            VerifyPhoneOutcome.Success => this.Ok(new VerifyPhoneResponse(
                true,
                result.Message ?? "手機號碼驗證成功。",
                request.PhoneNumber,
                result.VerifiedAt)),
            VerifyPhoneOutcome.Expired => this.Problem(
                type: "https://auth.1111.com.tw/errors/sms-otp-expired",
                title: "驗證碼已過期",
                detail: result.Message,
                statusCode: StatusCodes.Status400BadRequest),
            VerifyPhoneOutcome.MaxAttemptsReached => this.Problem(
                type: "https://auth.1111.com.tw/errors/sms-otp-max-attempts",
                title: "驗證碼嘗試次數已達上限，請重新發送",
                detail: result.Message,
                statusCode: StatusCodes.Status400BadRequest),
            _ => this.Problem(
                type: "https://auth.1111.com.tw/errors/invalid-sms-otp",
                title: "驗證碼錯誤",
                detail: result.Message,
                statusCode: StatusCodes.Status400BadRequest),
        };
    }
}


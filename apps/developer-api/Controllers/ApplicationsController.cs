using AuthShared;
using AuthShared.Web;
using DeveloperApi.Contracts;
using DeveloperApi.Entities;
using DeveloperApi.Repositories;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenIddict.Abstractions;

namespace DeveloperApi.Controllers;

[Route("api/v1/applications")]
[Authorize(Policy = AuthPolicies.DeveloperApi)]
public class ApplicationsController(
    ApplicationRepository repository,
    OAuthClientRepository oauthClients,
    IValidator<ApplicationRequest> validator,
    IValidator<CreateApplicationRequest> createValidator,
    IValidator<FieldConsentsUpdateRequest> fieldConsentsValidator,
    TimeProvider timeProvider) : ApiControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(ApplicationListResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken cancellationToken)
    {
        var applications = await repository.ListAsync(this.CurrentMemberId(), cancellationToken);
        var consentsByApp = await repository.ListFieldConsentsByApplicationIdsAsync(
            [.. applications.Select(a => a.Id)], cancellationToken);
        var activeCountsByClient = await repository.CountActiveMembersByClientIdsAsync(
            [.. applications.Select(a => a.ClientId)], cancellationToken);
        return this.Ok(new ApplicationListResponse(
            [.. applications.Select(a => ApplicationResponse.From(
                a,
                consentsByApp.GetValueOrDefault(a.Id),
                activeCountsByClient.GetValueOrDefault(a.ClientId)))]));
    }

    [HttpGet("{applicationId:guid}")]
    [ProducesResponseType(typeof(ApplicationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid applicationId, CancellationToken cancellationToken)
    {
        var application = await repository.FindAsync(this.CurrentMemberId(), applicationId, cancellationToken);
        if (application is null)
        {
            return this.NotFoundProblem();
        }

        var consents = await repository.ListFieldConsentsAsync(application.Id, cancellationToken);
        var activeMemberCount = await repository.CountActiveMembersByClientIdAsync(application.ClientId, cancellationToken);
        return this.Ok(ApplicationResponse.From(application, consents, activeMemberCount));
    }

    [HttpPost]
    [ProducesResponseType(typeof(ApplicationResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Create(CreateApplicationRequest request, CancellationToken cancellationToken)
    {
        var validation = await createValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return this.ToValidationProblem(validation);
        }

        var now = timeProvider.GetUtcNow();
        var application = new DeveloperApplication
        {
            Id = Guid.NewGuid(),
            OwnerMemberId = this.CurrentMemberId(),
            ClientId = Guid.NewGuid().ToString("N"),
            Name = request.Name,
            Description = request.Description,
            ContactEmail = request.ContactEmail,
            LogoUrl = NullIfEmpty(request.LogoUrl),
            HomepageUrl = NullIfEmpty(request.HomepageUrl),
            Purpose = request.Purpose,
            OrganizationName = NullIfEmpty(request.OrganizationName),
            Status = ApplicationStatus.PendingReview,
            CreatedAt = now,
            UpdatedAt = now,
        };
        await using var transaction = await repository.BeginTransactionAsync(cancellationToken);
        repository.Add(application);
        if (request.FieldConsents is { Count: > 0 })
        {
            await repository.ReplaceStageFieldConsentsAsync(
                application.Id, MemberConsentFields.StagePending, request.FieldConsents, cancellationToken);
        }

        await repository.SaveChangesAsync(cancellationToken);
        await oauthClients.SaveConfigAsync(application, request.OAuthClient, cancellationToken, setPendingApproval: true);
        await transaction.CommitAsync(cancellationToken);

        var consents = await repository.ListFieldConsentsAsync(application.Id, cancellationToken);
        return this.CreatedAtAction(nameof(this.Get), new { applicationId = application.Id }, ApplicationResponse.From(application, consents, activeMemberCount: 0));
    }

    [HttpPut("{applicationId:guid}")]
    [ProducesResponseType(typeof(ApplicationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(Guid applicationId, ApplicationRequest request, CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return this.ToValidationProblem(validation);
        }

        await using var transaction = await repository.BeginTransactionAsync(cancellationToken);
        var application = await repository.FindForUpdateAsync(this.CurrentMemberId(), applicationId, cancellationToken);
        if (application is null)
        {
            return this.NotFoundProblem();
        }

        if (application.Status == ApplicationStatus.PendingReview)
        {
            return this.ConflictProblem("申請單審核中，鎖定無法修改。");
        }

        application.Name = request.Name;
        application.Description = request.Description;
        application.ContactEmail = request.ContactEmail;
        application.LogoUrl = NullIfEmpty(request.LogoUrl);
        application.HomepageUrl = NullIfEmpty(request.HomepageUrl);
        application.Purpose = request.Purpose;
        application.OrganizationName = NullIfEmpty(request.OrganizationName);
        application.UpdatedAt = timeProvider.GetUtcNow();

        return await this.HandleConcurrencyAsync(async () =>
        {
            await repository.SaveChangesAsync(cancellationToken);
            await oauthClients.RenameAsync(application.ClientId, application.Name, cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            var consents = await repository.ListFieldConsentsAsync(application.Id, cancellationToken);
            var activeMemberCount = await repository.CountActiveMembersByClientIdAsync(application.ClientId, cancellationToken);
            return this.Ok(ApplicationResponse.From(application, consents, activeMemberCount));
        });
    }

    [HttpPost("{applicationId:guid}/resubmit")]
    [ProducesResponseType(typeof(ApplicationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Resubmit(Guid applicationId, CreateApplicationRequest request, CancellationToken cancellationToken)
    {
        var validation = await createValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return this.ToValidationProblem(validation);
        }

        await using var transaction = await repository.BeginTransactionAsync(cancellationToken);
        var application = await repository.FindForUpdateAsync(this.CurrentMemberId(), applicationId, cancellationToken);
        if (application is null)
        {
            return this.NotFoundProblem();
        }

        if (application.Status != ApplicationStatus.Rejected)
        {
            return this.ConflictProblem("只有已退件的申請單才能重新送出審核。");
        }

        application.Name = request.Name;
        application.Description = request.Description;
        application.ContactEmail = request.ContactEmail;
        application.LogoUrl = NullIfEmpty(request.LogoUrl);
        application.HomepageUrl = NullIfEmpty(request.HomepageUrl);
        application.Purpose = request.Purpose;
        application.OrganizationName = NullIfEmpty(request.OrganizationName);
        application.Status = ApplicationStatus.PendingReview;
        application.ReviewComment = null;
        application.UpdatedAt = timeProvider.GetUtcNow();

        return await this.HandleConcurrencyAsync(async () =>
        {
            await repository.ReplaceStageFieldConsentsAsync(
                application.Id, MemberConsentFields.StagePending, request.FieldConsents ?? [], cancellationToken);
            await repository.SaveChangesAsync(cancellationToken);
            await oauthClients.SaveConfigAsync(application, request.OAuthClient, cancellationToken, setPendingApproval: true);
            await transaction.CommitAsync(cancellationToken);

            var consents = await repository.ListFieldConsentsAsync(application.Id, cancellationToken);
            var activeMemberCount = await repository.CountActiveMembersByClientIdAsync(application.ClientId, cancellationToken);
            return this.Ok(ApplicationResponse.From(application, consents, activeMemberCount));
        });
    }

    [HttpPut("{applicationId:guid}/field-consents")]
    [ProducesResponseType(typeof(ApplicationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateFieldConsents(
        Guid applicationId, FieldConsentsUpdateRequest request, CancellationToken cancellationToken)
    {
        var validation = await fieldConsentsValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return this.ToValidationProblem(validation);
        }

        await using var transaction = await repository.BeginTransactionAsync(cancellationToken);
        var application = await repository.FindForUpdateAsync(this.CurrentMemberId(), applicationId, cancellationToken);
        if (application is null)
        {
            return this.NotFoundProblem();
        }

        if (application.Status != ApplicationStatus.Active)
        {
            return this.ConflictProblem("只有啟用中的應用程式可變更會員資料欄位設定。");
        }

        var existingConsents = await repository.ListFieldConsentsAsync(application.Id, cancellationToken);
        var approved = existingConsents
            .Where(c => c.Stage == MemberConsentFields.StageApproved)
            .ToDictionary(c => c.Field, StringComparer.Ordinal);

        // 就地縮減生效中設定（移除欄位、必要改選填），保留既有欄位的 AddedAt；純縮減與混合變更共用。
        await repository.ShrinkApprovedFieldConsentsAsync(application.Id, request.FieldConsents, cancellationToken);

        if (IsShrinkOnly(approved, request.FieldConsents))
        {
            await repository.DeleteStageFieldConsentsAsync(application.Id, MemberConsentFields.StagePending, cancellationToken);
            application.FieldChangeStatus = FieldChangeStatus.None;
            application.FieldChangeReviewComment = null;
        }
        else
        {
            await repository.ReplaceStageFieldConsentsAsync(
                application.Id, MemberConsentFields.StagePending, request.FieldConsents, cancellationToken);
            application.FieldChangeStatus = FieldChangeStatus.PendingReview;
            application.FieldChangeReviewComment = null;
        }

        application.UpdatedAt = timeProvider.GetUtcNow();
        await repository.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var updatedConsents = await repository.ListFieldConsentsAsync(application.Id, cancellationToken);
        var activeMemberCount = await repository.CountActiveMembersByClientIdAsync(application.ClientId, cancellationToken);
        return this.Ok(ApplicationResponse.From(application, updatedConsents, activeMemberCount));
    }

    private static bool IsShrinkOnly(
        IReadOnlyDictionary<string, DeveloperApplicationFieldConsent> approved,
        IReadOnlyList<FieldConsentItem> target) =>
        target.All(item =>
            approved.TryGetValue(item.Field, out var current) &&
            item.Purpose.Trim() == current.Purpose &&
            (!item.Required || current.Required));

    private async Task<IActionResult> HandleConcurrencyAsync(Func<Task<IActionResult>> action)
    {
        try
        {
            return await action();
        }
        catch (OpenIddictExceptions.ConcurrencyException)
        {
            return this.ConflictProblem("Client 設定同時被其他請求修改，請重新載入後再試。");
        }
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
}

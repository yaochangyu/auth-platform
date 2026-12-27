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
    TimeProvider timeProvider) : ApiControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(ApplicationListResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken cancellationToken)
    {
        var applications = await repository.ListAsync(this.CurrentMemberId(), cancellationToken);
        return this.Ok(new ApplicationListResponse(applications.Select(ApplicationResponse.From).ToList()));
    }

    [HttpGet("{applicationId:guid}")]
    [ProducesResponseType(typeof(ApplicationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid applicationId, CancellationToken cancellationToken)
    {
        var application = await repository.FindAsync(this.CurrentMemberId(), applicationId, cancellationToken);
        return application is null ? this.NotFoundProblem() : this.Ok(ApplicationResponse.From(application));
    }

    [HttpPost]
    [ProducesResponseType(typeof(ApplicationResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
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
        await repository.SaveChangesAsync(cancellationToken);
        await oauthClients.SaveConfigAsync(application, request.OAuthClient, cancellationToken, setPendingApproval: true);
        await transaction.CommitAsync(cancellationToken);

        return this.CreatedAtAction(nameof(this.Get), new { applicationId = application.Id }, ApplicationResponse.From(application));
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

            return this.Ok(ApplicationResponse.From(application));
        });
    }

    [HttpPost("{applicationId:guid}/resubmit")]
    [ProducesResponseType(typeof(ApplicationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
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
            await repository.SaveChangesAsync(cancellationToken);
            await oauthClients.SaveConfigAsync(application, request.OAuthClient, cancellationToken, setPendingApproval: true);
            await transaction.CommitAsync(cancellationToken);

            return this.Ok(ApplicationResponse.From(application));
        });
    }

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

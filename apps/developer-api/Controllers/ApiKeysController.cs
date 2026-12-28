using System.Text.Json;
using AuthShared;
using AuthShared.Web;
using DeveloperApi.Contracts;
using DeveloperApi.Repositories;
using DeveloperApi.Security;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DeveloperApi.Controllers;

[Route("api/v1/applications/{applicationId:guid}/api-keys")]
[Authorize(Policy = AuthPolicies.DeveloperApi)]
public class ApiKeysController(
    ApplicationRepository applications,
    ApiKeyRepository apiKeys,
    DeveloperAudit audit,
    IValidator<ApiKeyRequest> validator,
    TimeProvider timeProvider) : ApiControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(ApiKeyListResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> List(Guid applicationId, CancellationToken cancellationToken)
    {
        if (await applications.FindAsync(this.CurrentMemberId(), applicationId, cancellationToken) is null)
        {
            return this.NotFoundProblem();
        }

        var now = timeProvider.GetUtcNow();
        var keys = await apiKeys.ListAsync(applicationId, cancellationToken);
        return this.Ok(new ApiKeyListResponse([.. keys.Select(key => ApiKeySummary.From(key, now))], ApiKeyRepository.AllowedScopes));
    }

    [HttpPost]
    [ProducesResponseType(typeof(IssuedApiKeyResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Create(Guid applicationId, ApiKeyRequest request, CancellationToken cancellationToken)
    {
        await using var transaction = await applications.BeginTransactionAsync(cancellationToken);

        var project = await applications.FindForShareAsync(this.CurrentMemberId(), applicationId, cancellationToken);
        if (project is null)
        {
            return this.NotFoundProblem();
        }

        if (project.Status != ApplicationStatus.Active)
        {
            return this.ConflictProblem("應用程式尚未核准上線，無法建立 API Key。");
        }

        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return this.ToValidationProblem(validation);
        }

        var created = await apiKeys.CreateAsync(
            applicationId, request.Name, request.Environment, request.Scopes, timeProvider.GetUtcNow(), request.ExpiresAt, cancellationToken);

        var payload = JsonSerializer.Serialize(new
        {
            apiKeyId = created.Entity.Id,
            prefix = created.Entity.Prefix,
            environment = created.Entity.Environment.ToString(),
            scopes = created.Entity.Scopes,
            expiresAt = created.Entity.ExpiresAt,
        });
        await audit.WriteAsync(
            this.CurrentMemberId(),
            applicationId,
            DeveloperAuditActions.ApiKeyIssue,
            beforeJson: null,
            afterJson: payload,
            detailsJson: payload,
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        // 明文只回應這一次，禁止任何快取。
        this.Response.Headers.CacheControl = "no-store";
        return this.StatusCode(
            StatusCodes.Status201Created,
            new IssuedApiKeyResponse(
                created.Entity.Id, created.ApiKey, created.ApiSecret, created.Entity.Prefix, created.Entity.Scopes, created.Entity.CreatedAt, created.Entity.ExpiresAt));
    }

    [HttpDelete("{keyId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Revoke(Guid applicationId, Guid keyId, CancellationToken cancellationToken)
    {
        await using var transaction = await applications.BeginTransactionAsync(cancellationToken);
        if (await applications.FindForUpdateAsync(this.CurrentMemberId(), applicationId, cancellationToken) is null)
        {
            return this.NotFoundProblem();
        }

        var key = await apiKeys.FindAsync(applicationId, keyId, cancellationToken);
        if (key is null || key.RevokedAt is not null)
        {
            return this.NotFoundProblem();
        }

        key.RevokedAt = timeProvider.GetUtcNow();
        await apiKeys.SaveChangesAsync(cancellationToken);

        var payload = JsonSerializer.Serialize(new { apiKeyId = key.Id, prefix = key.Prefix });
        await audit.WriteAsync(
            this.CurrentMemberId(),
            applicationId,
            DeveloperAuditActions.ApiKeyRevoke,
            beforeJson: payload,
            afterJson: null,
            detailsJson: payload,
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return this.NoContent();
    }
}

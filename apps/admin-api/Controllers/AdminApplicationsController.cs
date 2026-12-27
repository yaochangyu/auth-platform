using AdminApi.Contracts;
using AdminApi.Infrastructure;
using AdminApi.Services;
using AuthShared;
using AuthShared.Web;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace AdminApi.Controllers;

[Route("api/v1/admin/applications")]
[Authorize(Policy = AuthPolicies.Admin)]
public class AdminApplicationsController(
    AdminApiDbContext dbContext,
    IOpenIddictApplicationManager clients,
    ApplicationStatusService statusService,
    IValidator<StatusChangeRequest> validator,
    IValidator<FieldChangeReviewRequest> fieldChangeValidator) : ApiControllerBase
{
    private const int MaxPageSize = 100;

    [HttpGet]
    [ProducesResponseType(typeof(AdminApplicationListResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] ApplicationStatus? status,
        [FromQuery] FieldChangeStatus? fieldChangeStatus = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);

        var query = dbContext.Applications.AsNoTracking()
            .Where(application => (status == null || application.Status == status)
                && (fieldChangeStatus == null || application.FieldChangeStatus == fieldChangeStatus));
        var total = await query.CountAsync(cancellationToken);
        var items = await query.OrderByDescending(application => application.CreatedAt).ThenBy(application => application.Id)
            .Skip((int)Math.Min((page - 1L) * pageSize, int.MaxValue)).Take(pageSize).ToListAsync(cancellationToken);

        var clientIds = items.Select(item => item.ClientId).ToList();
        var clientTypeMap = await dbContext.Set<OpenIddictEntityFrameworkCoreApplication>()
            .AsNoTracking()
            .Where(app => app.ClientId != null && clientIds.Contains(app.ClientId))
            .ToDictionaryAsync(app => app.ClientId!, app => app.ClientType, cancellationToken);

        var ownerIds = items.Select(item => item.OwnerMemberId).Distinct().ToArray();
        var ownerStatusMap = ownerIds.Length == 0
            ? new Dictionary<Guid, int>()
            : await dbContext.Database
                .SqlQuery<OwnerStatusRow>($"select id as \"Id\", status as \"Status\" from members where id = any({ownerIds})")
                .ToDictionaryAsync(row => row.Id, row => row.Status, cancellationToken);

        return this.Ok(new AdminApplicationListResponse(
            [.. items.Select(item => AdminApplicationResponse.From(
                item,
                ToMemberStatus(ownerStatusMap.TryGetValue(item.OwnerMemberId, out var ownerStatus) ? ownerStatus : null),
                ToClientType(clientTypeMap.GetValueOrDefault(item.ClientId))))],
            total,
            page,
            pageSize));
    }

    [HttpGet("{applicationId:guid}")]
    [ProducesResponseType(typeof(AdminApplicationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid applicationId, CancellationToken cancellationToken)
    {
        var application = await dbContext.Applications.AsNoTracking().SingleOrDefaultAsync(item => item.Id == applicationId, cancellationToken);
        if (application is null)
        {
            return this.NotFoundProblem();
        }

        OAuthClientType? clientType = null;
        IReadOnlyList<string> redirectUris = [];
        IReadOnlyList<string> postLogoutRedirectUris = [];
        IReadOnlyList<string> scopes = [];

        if (await clients.FindByClientIdAsync(application.ClientId, cancellationToken) is { } client)
        {
            clientType = ToClientType(await clients.GetClientTypeAsync(client, cancellationToken));
            redirectUris = [.. await clients.GetRedirectUrisAsync(client, cancellationToken)];
            postLogoutRedirectUris = [.. await clients.GetPostLogoutRedirectUrisAsync(client, cancellationToken)];
            scopes =
            [
                .. (await clients.GetPermissionsAsync(client, cancellationToken))
                    .Where(permission => permission.StartsWith(Permissions.Prefixes.Scope, StringComparison.Ordinal))
                    .Select(permission => permission[Permissions.Prefixes.Scope.Length..]),
            ];
        }

        var ownerStatus = await dbContext.Database
            .SqlQuery<int?>($"select status as \"Value\" from members where id = {application.OwnerMemberId}")
            .SingleOrDefaultAsync(cancellationToken);

        var fieldConsents = await dbContext.ApplicationFieldConsents
            .AsNoTracking()
            .Where(c => c.ApplicationId == application.Id)
            .OrderBy(c => c.Field)
            .ToListAsync(cancellationToken);

        return this.Ok(AdminApplicationResponse.From(
            application,
            ToMemberStatus(ownerStatus),
            clientType,
            redirectUris,
            postLogoutRedirectUris,
            scopes,
            fieldConsents));
    }

    private static string ToMemberStatus(int? status) => status switch
    {
        0 => "Pending",
        1 => "Active",
        _ => "Suspended",
    };

    private sealed record OwnerStatusRow(Guid Id, int Status);

    private static OAuthClientType? ToClientType(string? type) => type switch
    {
        ClientTypes.Public => OAuthClientType.Public,
        ClientTypes.Confidential => OAuthClientType.Confidential,
        _ => null,
    };

    [HttpPut("{applicationId:guid}/status")]
    [ProducesResponseType(typeof(StatusChangeResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ChangeStatus(Guid applicationId, StatusChangeRequest request, CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return this.ToValidationProblem(validation);
        }

        var clientIp = this.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var execution = await statusService.ChangeAsync(
            this.CurrentMemberId(), clientIp, applicationId, request.Status, request.Reason, cancellationToken);

        return execution.Outcome switch
        {
            StatusChangeOutcome.NotFound => this.NotFoundProblem(),
            StatusChangeOutcome.Unchanged => this.ConflictProblem($"應用程式已經是 {request.Status} 狀態。"),
            StatusChangeOutcome.InvalidTransition => this.ConflictProblem(execution.ErrorMessage ?? "目前狀態不允許此轉換。"),
            StatusChangeOutcome.OwnerSuspended => this.Problem(
                type: "https://auth.1111.com.tw/errors/owner-suspended",
                title: execution.ErrorMessage ?? "擁有者已停權，無法核准或取消停用。",
                statusCode: StatusCodes.Status409Conflict),
            _ => this.Ok(execution.Result),
        };
    }

    [HttpPut("{applicationId:guid}/field-changes/review")]
    [ProducesResponseType(typeof(AdminApplicationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ReviewFieldChanges(
        Guid applicationId, FieldChangeReviewRequest request, CancellationToken cancellationToken)
    {
        var validation = await fieldChangeValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return this.ToValidationProblem(validation);
        }

        var clientIp = this.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var (outcome, application, errorMessage) = await statusService.ReviewFieldChangesAsync(
            this.CurrentMemberId(), clientIp, applicationId, request.Decision, request.Reason, cancellationToken);

        return outcome switch
        {
            StatusChangeOutcome.NotFound => this.NotFoundProblem(),
            StatusChangeOutcome.InvalidTransition => this.ConflictProblem(errorMessage ?? "目前狀態不允許審核欄位變更。"),
            _ => this.Ok(application),
        };
    }
}

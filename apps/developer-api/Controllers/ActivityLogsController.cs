using AuthShared.Web;
using DeveloperApi.Contracts;
using DeveloperApi.Repositories;
using DeveloperApi.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DeveloperApi.Controllers;

[Route("api/v1/applications/{applicationId:guid}/activity-logs")]
[Authorize(Policy = AuthPolicies.DeveloperApi)]
public class ActivityLogsController(
    ApplicationRepository applications,
    DeveloperAudit audit) : ApiControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(ActivityLogListResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> List(
        Guid applicationId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        if (await applications.FindAsync(this.CurrentMemberId(), applicationId, cancellationToken) is null)
        {
            return this.NotFoundProblem();
        }

        return this.Ok(await audit.ListAsync(applicationId, page, pageSize, cancellationToken));
    }
}

using ERPEZ.Api.Extensions;
using ERPEZ.Application.Features.Procurement.SupplierPortal.Dtos;
using ERPEZ.Application.Features.Procurement.SupplierPortal.Queries.GetPublicApplicationStatus;
using ERPEZ.Shared.Common;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ERPEZ.Api.Controllers;

[AllowAnonymous]
[Route("api/public/applications")]
[ApiController]
public class PublicApplicationsController(ISender mediator) : ControllerBase
{
    [HttpGet("{id:guid}")]
    [EnableRateLimiting(PublicRateLimitPolicies.publicStatus)]
    [ProducesResponseType(typeof(ApiResponse<PublicApplicationStatusDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> GetApplicationStatus(Guid id)
    {
        // WP-0.5b M-2a: Accept applicant TIN strictly via HTTP header (never query string)
        // so supplier tax identifiers do not leak into URLs, access logs, or browser history.
        var effectiveTin = Request?.Headers["X-Applicant-Tin"].FirstOrDefault();

        if (Response?.Headers != null)
        {
            Response.Headers["Cache-Control"] = "private, no-store, no-cache";
            Response.Headers["Pragma"] = "no-cache";
        }

        var result = await mediator.Send(new GetPublicApplicationStatusQuery(id, effectiveTin));
        return result.Succeeded ? Ok(result) : NotFound(result);
    }
}

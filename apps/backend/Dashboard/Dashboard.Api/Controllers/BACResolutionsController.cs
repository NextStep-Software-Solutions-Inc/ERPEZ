using System;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Shared.Authorization;
using ERPEZ.Application.Features.Procurement.BACResolutions.Commands.ApproveBACResolution;
using ERPEZ.Application.Features.Procurement.BACResolutions.Queries.GetBACResolutionSignatoriesPreview;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Shared.Constants;
using ERPEZ.Shared.Common;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ERPEZ.Api.Controllers;

/// <summary>
/// Resolution-scoped BAC Resolution endpoints (B0.6).
/// Thin MediatR controller delegating authorization, validation, and atomic snapshot locking to Application handlers.
/// </summary>
[ApiController]
[Route("api/bac/resolutions")]
[Authorize]
public sealed class BACResolutionsController(ISender sender) : ControllerBase
{
    [HttpGet("{resolutionId:guid}/signatories-preview")]
    [HasPermission(Permissions.Procurement.bacManage)]
    [ProducesResponseType(typeof(ApiResponse<ResolvedBacResolutionSignatories>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetSignatoriesPreview(Guid resolutionId, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new GetBACResolutionSignatoriesPreviewQuery(resolutionId), cancellationToken);
        return Ok(result);
    }

    [HttpPost("{resolutionId:guid}/approve")]
    [HasPermission(Permissions.Procurement.bacManage)]
    [ProducesResponseType(typeof(ApiResponse<BacResolutionSignatorySnapshot>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ApproveResolution(
        Guid resolutionId,
        [FromBody] ApproveBACResolutionRequest? request,
        CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new ApproveBACResolutionCommand(resolutionId, request?.Remarks),
            cancellationToken);
        return Ok(result);
    }
}

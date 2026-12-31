using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Features.Procurement.BiddingRounds.Commands.ActivateBiddingRound;
using ERPEZ.Application.Features.Procurement.BiddingRounds.Dtos;
using ERPEZ.Application.Features.Procurement.BiddingRounds.Queries.GetBiddingRoundById;
using ERPEZ.Application.Features.Procurement.BiddingRounds.Queries.GetProjectBiddingRounds;
using ERPEZ.Shared.Authorization;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Constants;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ERPEZ.Api.Controllers;

/// <summary>
/// Read-only BiddingRound inspection endpoints (Phase A.2.1).
/// Subsequent-round creation, Failure of Bidding, and Mandatory Review write endpoints remain in Phase A.3.
/// </summary>
[Route("bac/projects/{projectId:guid}/bidding-rounds")]
[ApiController]
[Authorize]
[HasPermission(Permissions.Procurement.bacManage)]
public class BiddingRoundsController(ISender mediator) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<List<BiddingRoundSummaryDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetProjectBiddingRounds(Guid projectId, CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new GetProjectBiddingRoundsQuery(projectId), cancellationToken);
        return Ok(result);
    }

    [HttpGet("{roundId:guid}")]
    [ProducesResponseType(typeof(ApiResponse<BiddingRoundDetailDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetBiddingRoundById(Guid projectId, Guid roundId, CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new GetBiddingRoundByIdQuery(projectId, roundId), cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Explicitly activate a Draft BiddingRound after project approval and schedule confirmation/locking (Phase A.2.1b C-1).
    /// </summary>
    [HttpPost("{roundId:guid}/activate")]
    [ProducesResponseType(typeof(ApiResponse<BiddingRoundSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ActivateBiddingRound(Guid projectId, Guid roundId, CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new ActivateBiddingRoundCommand(projectId, roundId), cancellationToken);
        return Ok(result);
    }
}

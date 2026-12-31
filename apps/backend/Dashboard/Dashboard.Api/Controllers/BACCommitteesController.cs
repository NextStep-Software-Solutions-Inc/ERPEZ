using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Features.Procurement.BACCommittees.Commands.CreateBACCommittee;
using ERPEZ.Application.Features.Procurement.BACCommittees.Commands.UpdateBACCommittee;
using ERPEZ.Application.Features.Procurement.BACCommittees.Dtos;
using ERPEZ.Application.Features.Procurement.BACCommittees.Queries.GetBACCommitteeById;
using ERPEZ.Application.Features.Procurement.BACCommittees.Queries.GetBACCommittees;
using ERPEZ.Application.Interfaces;
using ERPEZ.Shared.Authorization;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Constants;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ERPEZ.Api.Controllers;

/// <summary>
/// Manages agency-level BAC, TWG, and Secretariat committees (multiple committees per tenant).
/// Thin Clean Architecture controller delegating all logic to MediatR Application handlers.
/// </summary>
[ApiController]
[Authorize]
[Route("api/bac/committees")]
public class BACCommitteesController(ISender mediator, ICurrentUserService? currentUserService = null) : ControllerBase
{
    private string GetCurrentActor() =>
        !string.IsNullOrWhiteSpace(currentUserService?.Username)
            ? currentUserService.Username
            : (User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? User?.FindFirstValue("sub") ?? "system");

    [HttpGet]
    [HasPermission(Permissions.Procurement.bacManage)]
    [ProducesResponseType(typeof(ApiResponse<List<BACCommitteeDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAll([FromQuery] bool activeOnly = false, CancellationToken cancellationToken = default)
    {
        var result = await mediator.Send(new GetBACCommitteesQuery(activeOnly), cancellationToken);
        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Procurement.bacManage)]
    [ProducesResponseType(typeof(ApiResponse<BACCommitteeDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken = default)
    {
        var result = await mediator.Send(new GetBACCommitteeByIdQuery(id), cancellationToken);
        return Ok(result);
    }

    [HttpPost]
    [HasPermission(Permissions.Procurement.bacManage)]
    [ProducesResponseType(typeof(ApiResponse<BACCommitteeDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create([FromBody] CreateBACCommitteeRequest request, CancellationToken cancellationToken = default)
    {
        var command = new CreateBACCommitteeCommand(
            request.Name,
            request.Code,
            request.CommitteeType,
            request.CustomClassification,
            request.Description,
            GetCurrentActor());

        var result = await mediator.Send(command, cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id = result.Data!.Id }, result);
    }

    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Procurement.bacManage)]
    [ProducesResponseType(typeof(ApiResponse<BACCommitteeDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateBACCommitteeRequest request, CancellationToken cancellationToken = default)
    {
        var command = new UpdateBACCommitteeCommand(
            id,
            request.Name,
            request.CommitteeType,
            request.CustomClassification,
            request.Description,
            request.IsActive,
            GetCurrentActor());

        var result = await mediator.Send(command, cancellationToken);
        return Ok(result);
    }
}

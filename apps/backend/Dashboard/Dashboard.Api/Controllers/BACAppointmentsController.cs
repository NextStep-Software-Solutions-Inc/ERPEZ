using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Features.Procurement.BACAppointments.Commands.ActivateBACAppointment;
using ERPEZ.Application.Features.Procurement.BACAppointments.Commands.AssignBACAppointmentProject;
using ERPEZ.Application.Features.Procurement.BACAppointments.Commands.CreateBACAppointment;
using ERPEZ.Application.Features.Procurement.BACAppointments.Commands.LinkBACAppointmentUser;
using ERPEZ.Application.Features.Procurement.BACAppointments.Commands.RemoveBACAppointmentProjectAssignment;
using ERPEZ.Application.Features.Procurement.BACAppointments.Commands.RevokeBACAppointment;
using ERPEZ.Application.Features.Procurement.BACAppointments.Commands.SupersedeBACAppointment;
using ERPEZ.Application.Features.Procurement.BACAppointments.Commands.UnlinkBACAppointmentUser;
using ERPEZ.Application.Features.Procurement.BACAppointments.Dtos;
using ERPEZ.Application.Features.Procurement.BACAppointments.Queries.GetBACAppointmentById;
using ERPEZ.Application.Features.Procurement.BACAppointments.Queries.GetBACAppointmentHistory;
using ERPEZ.Application.Features.Procurement.BACAppointments.Queries.GetBACAppointments;
using ERPEZ.Application.Features.Procurement.BACAppointments.Queries.VerifyMyBACAppointment;
using ERPEZ.Application.Interfaces;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Domain.Enums;
using ERPEZ.Shared.Authorization;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Constants;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ERPEZ.Api.Controllers;

/// <summary>
/// Manages official BAC/TWG appointments, account linkage, supersession/revocation history, and project assignments.
/// Thin Clean Architecture controller delegating all logic to MediatR Application handlers.
/// </summary>
[ApiController]
[Authorize]
[Route("api/bac/appointments")]
public class BACAppointmentsController(ISender mediator, ICurrentUserService? currentUserService = null) : ControllerBase
{
    private string GetCurrentActor() =>
        !string.IsNullOrWhiteSpace(currentUserService?.Username)
            ? currentUserService.Username
            : (User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? User?.FindFirstValue("sub") ?? "system");

    private string GetCurrentSubject() =>
        User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? User?.FindFirstValue("sub") ?? GetCurrentActor();

    [HttpGet]
    [HasPermission(Permissions.Procurement.bacManage)]
    [ProducesResponseType(typeof(ApiResponse<List<BACAppointmentDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAll(
        [FromQuery] Guid? committeeId = null,
        [FromQuery] BACAppointmentStatus? status = null,
        [FromQuery] Guid? userId = null,
        [FromQuery] DateOnly? asOfDate = null,
        CancellationToken cancellationToken = default)
    {
        var result = await mediator.Send(new GetBACAppointmentsQuery(committeeId, status, userId, asOfDate), cancellationToken);
        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Procurement.bacManage)]
    [ProducesResponseType(typeof(ApiResponse<BACAppointmentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken = default)
    {
        var result = await mediator.Send(new GetBACAppointmentByIdQuery(id), cancellationToken);
        return Ok(result);
    }

    [HttpGet("{id:guid}/history")]
    [HasPermission(Permissions.Procurement.bacManage)]
    [ProducesResponseType(typeof(ApiResponse<List<BACAppointmentDto>>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetHistory(Guid id, CancellationToken cancellationToken = default)
    {
        var result = await mediator.Send(new GetBACAppointmentHistoryQuery(id), cancellationToken);
        return Ok(result);
    }

    [HttpPost]
    [HasPermission(Permissions.Procurement.bacManage)]
    [ProducesResponseType(typeof(ApiResponse<BACAppointmentDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Create([FromBody] CreateBACAppointmentRequest request, CancellationToken cancellationToken = default)
    {
        var result = await mediator.Send(new CreateBACAppointmentCommand(request, GetCurrentActor()), cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id = result.Data!.Id }, result);
    }

    [HttpPost("{id:guid}/activate")]
    [HasPermission(Permissions.Procurement.bacManage)]
    [ProducesResponseType(typeof(ApiResponse<BACAppointmentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Activate(Guid id, CancellationToken cancellationToken = default)
    {
        var result = await mediator.Send(new ActivateBACAppointmentCommand(id, GetCurrentActor()), cancellationToken);
        return Ok(result);
    }

    [HttpPost("{id:guid}/link-user")]
    [HasPermission(Permissions.Procurement.bacManage)]
    [ProducesResponseType(typeof(ApiResponse<BACAppointmentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> LinkUser(Guid id, [FromBody] LinkAppointmentUserRequest request, CancellationToken cancellationToken = default)
    {
        var result = await mediator.Send(new LinkBACAppointmentUserCommand(id, request.UserId, GetCurrentActor()), cancellationToken);
        return Ok(result);
    }

    [HttpPost("{id:guid}/unlink-user")]
    [HasPermission(Permissions.Procurement.bacManage)]
    [ProducesResponseType(typeof(ApiResponse<BACAppointmentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UnlinkUser(Guid id, CancellationToken cancellationToken = default)
    {
        var result = await mediator.Send(new UnlinkBACAppointmentUserCommand(id, GetCurrentActor()), cancellationToken);
        return Ok(result);
    }

    [HttpPost("{id:guid}/supersede")]
    [HasPermission(Permissions.Procurement.bacManage)]
    [ProducesResponseType(typeof(ApiResponse<BACAppointmentDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Supersede(Guid id, [FromBody] SupersedeBACAppointmentRequest request, CancellationToken cancellationToken = default)
    {
        var result = await mediator.Send(new SupersedeBACAppointmentCommand(id, request, GetCurrentActor()), cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id = result.Data!.Id }, result);
    }

    [HttpPost("{id:guid}/revoke")]
    [HasPermission(Permissions.Procurement.bacManage)]
    [ProducesResponseType(typeof(ApiResponse<BACAppointmentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Revoke(Guid id, [FromBody] RevokeBACAppointmentRequest request, CancellationToken cancellationToken = default)
    {
        var result = await mediator.Send(new RevokeBACAppointmentCommand(id, request.RevocationOrderNumber, request.Reason, GetCurrentActor()), cancellationToken);
        return Ok(result);
    }

    [HttpPost("{id:guid}/project-assignments")]
    [HasPermission(Permissions.Procurement.bacManage)]
    [ProducesResponseType(typeof(ApiResponse<BACProjectAssignmentDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> AssignProject(Guid id, [FromBody] CreateBACProjectAssignmentRequest request, CancellationToken cancellationToken = default)
    {
        var result = await mediator.Send(
            new AssignBACAppointmentProjectCommand(id, request.ProcurementProjectId, request.EffectiveFrom, request.EffectiveTo, request.Remarks, GetCurrentActor()),
            cancellationToken);
        return StatusCode(StatusCodes.Status201Created, result);
    }

    [HttpDelete("{id:guid}/project-assignments/{assignmentId:guid}")]
    [HasPermission(Permissions.Procurement.bacManage)]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RemoveProjectAssignment(Guid id, Guid assignmentId, CancellationToken cancellationToken = default)
    {
        var result = await mediator.Send(new RemoveBACAppointmentProjectAssignmentCommand(id, assignmentId, GetCurrentActor()), cancellationToken);
        return Ok(result);
    }

    [HttpGet("verify")]
    [HasPermission(Permissions.Procurement.bacManage)]
    [ProducesResponseType(typeof(ApiResponse<BacAppointmentVerificationResult>), StatusCodes.Status200OK)]
    public async Task<IActionResult> VerifyMyAppointment(
        [FromQuery] Guid? procurementProjectId = null,
        [FromQuery] bool requireProjectAssignment = false,
        [FromQuery] DateOnly? asOfDate = null,
        CancellationToken cancellationToken = default)
    {
        var result = await mediator.Send(
            new VerifyMyBACAppointmentQuery(GetCurrentSubject(), procurementProjectId, requireProjectAssignment, asOfDate),
            cancellationToken);
        return Ok(result);
    }
}

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Interfaces;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Application.Services;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Enums;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace ERPEZ.Application.Features.Procurement.BidEvaluations.Commands.SubmitBiddingPackage;

public class SubmitBiddingPackageCommandHandler(
    IUnitOfWork unitOfWork,
    ICurrentUserService currentUserService,
    IBiddingRoundContextValidator? roundContextValidator = null,
    TimeProvider? timeProvider = null)
    : IRequestHandler<SubmitBiddingPackageCommand, ApiResponse<Guid>>
{
    public async Task<ApiResponse<Guid>> Handle(SubmitBiddingPackageCommand command, CancellationToken cancellationToken)
    {
        var project = await unitOfWork.ProcurementProjectRepository
            .GetByIdAsync(command.ProjectId, cancellationToken)
            ?? throw new NotFoundException("Procurement project not found.");

        var validator = roundContextValidator ?? new BiddingRoundContextValidator(unitOfWork);
        var round = await validator.ResolveAndValidateAsync(
            command.ProjectId,
            command.BiddingRoundId,
            BiddingRoundStageRequirement.ActiveOnly,
            cancellationToken);

        var supplier = await unitOfWork.SupplierRepository
            .GetByIdAsync(command.Request.SupplierId, cancellationToken)
            ?? throw new NotFoundException("Supplier not found.");

        if (command.Request.PublicSupplierApplicationId.HasValue)
        {
            var application = await unitOfWork.PublicSupplierApplicationRepository
                .GetByIdAsync(command.Request.PublicSupplierApplicationId.Value, cancellationToken)
                ?? throw new NotFoundException("Referenced public supplier application not found.");

            if (application.ProcurementProjectId != command.ProjectId || application.BiddingRoundId != round.Id)
            {
                throw new FluentValidation.ValidationException(
                    "The referenced public supplier application does not belong to this project and bidding round.");
            }
        }

        // Phase A.2.1c (NEW-1): Query the round-scoped Submission & Opening of Bids schedule directly
        // with its ProcurementActivityType so deadline validation works reliably on a fresh DbContext
        // and never silently allows submission when the schedule is missing.
        var submissionSchedule = await unitOfWork.BiddingActivityScheduleRepository.Query()
            .Include(s => s.ProcurementActivityType)
            .FirstOrDefaultAsync(s => !s.IsDeleted &&
                                      s.ProcurementProjectId == command.ProjectId &&
                                      s.BiddingRoundId == round.Id &&
                                      s.ProcurementActivityType != null &&
                                      s.ProcurementActivityType.SystemRole == ProcurementActivitySystemRole.SubmissionOpeningOfBids,
                cancellationToken);

        if (submissionSchedule == null)
        {
            throw new ConflictException(
                $"Cannot submit bidding package: no Submission & Opening of Bids schedule exists for Bidding Round {round.RoundNumber}.");
        }

        var submissionDeadline = submissionSchedule.EndDate != default
            ? submissionSchedule.EndDate
            : submissionSchedule.StartDate;
        var nowUtc = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;

        if (nowUtc > submissionDeadline)
        {
            throw new ForbiddenException(
                $"The submission deadline was {submissionDeadline:MMMM dd, yyyy 'at' hh:mm tt} UTC. Bid submissions are no longer accepted.");
        }

        // Duplicate submission guard per round + supplier
        var existingSubmissions = await unitOfWork.BiddingSubmissionRepository
            .FindAllAsync(s => s.ProcurementProjectId == command.ProjectId && s.BiddingRoundId == round.Id && s.SupplierId == command.Request.SupplierId && !s.IsDeleted, cancellationToken);

        if (existingSubmissions.Count > 0)
        {
            throw new FluentValidation.ValidationException("A bid submission already exists for this supplier in this bidding round.");
        }

        var actorName = currentUserService.Name ?? currentUserService.Username ?? "System";

        var submission = new BiddingSubmission
        {
            ProcurementProjectId = command.ProjectId,
            BiddingRoundId = round.Id,
            SupplierId = command.Request.SupplierId,
            PublicSupplierApplicationId = command.Request.PublicSupplierApplicationId,
            OriginalProposedAmount = command.Request.OriginalProposedAmount,
            BidSecurityType = command.Request.BidSecurityType,
            BidSecurityAmount = command.Request.BidSecurityAmount,
            BidSecurityNumber = command.Request.BidSecurityNumber,
            BidSecurityValidityDays = command.Request.BidSecurityValidityDays,
            SubmissionType = command.Request.SubmissionType,
            SubmittedAt = nowUtc,
            Remarks = command.Request.Remarks,
            CreatedBy = actorName
        };

        await unitOfWork.BiddingSubmissionRepository.AddAsync(submission, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return ApiResponse<Guid>.Success(submission.Id, "Bidding package submitted successfully.");
    }
}

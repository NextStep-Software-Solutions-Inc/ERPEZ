using ERPEZ.Application.Features.Procurement.Projects.Queries.GetProjectSupplierApplications;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Application.Services;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace ERPEZ.Application.Features.Procurement.Projects.Commands.EvaluateSupplierApplication;

public record EvaluateSupplierApplicationRequest
{
    public string EvaluationStatus { get; init; } = string.Empty;
    public string? Remarks { get; init; }
    public string? EvaluatedBy { get; init; }
}

public record EvaluateSupplierApplicationCommand : IRequest<ApiResponse<ProjectSupplierApplicationDto>>
{
    public Guid ProjectId { get; init; }
    public Guid ApplicationId { get; init; }
    public EvaluateSupplierApplicationRequest Request { get; init; } = new();
}

public class EvaluateSupplierApplicationCommandHandler(
    IUnitOfWork unitOfWork,
    IEnvelopeConfidentialityGuard envelopeConfidentialityGuard,
    IBiddingRoundContextValidator? roundContextValidator = null)
    : IRequestHandler<EvaluateSupplierApplicationCommand, ApiResponse<ProjectSupplierApplicationDto>>
{
    private readonly IEnvelopeConfidentialityGuard confidentialityGuard =
        envelopeConfidentialityGuard ?? throw new ArgumentNullException(nameof(envelopeConfidentialityGuard));
    public async Task<ApiResponse<ProjectSupplierApplicationDto>> Handle(
        EvaluateSupplierApplicationCommand command, CancellationToken cancellationToken)
    {
        var normalizedStatus = command.Request.EvaluationStatus?.Trim();
        if (string.IsNullOrEmpty(normalizedStatus))
        {
            throw new ValidationException("Evaluation status is required.");
        }

        if (string.Equals(normalizedStatus, "Failed", StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrWhiteSpace(command.Request.Remarks))
        {
            throw new ValidationException("Remarks are required when marking a submission as Failed.");
        }

        // 1. Check if it's a Public Portal Application
        var application = await unitOfWork.PublicSupplierApplicationRepository.Query()
            .Include(a => a.BiddingRound)
            .Include(a => a.UploadedDocuments)
                .ThenInclude(d => d.ChecklistItem)
                    .ThenInclude(c => c.MasterDocumentType)
            .FirstOrDefaultAsync(
                a => a.Id == command.ApplicationId && a.ProcurementProjectId == command.ProjectId && !a.IsDeleted,
                cancellationToken);

        if (application != null)
        {
            // Phase A.2.1b (C-2): Only enforce ActiveOnly BiddingRound when the application is round-scoped
            // (non-competitive SVP/Shopping applications have BiddingRoundId == null and must remain evaluable).
            if (application.BiddingRoundId.HasValue)
            {
                var validator = roundContextValidator ?? new BiddingRoundContextValidator(unitOfWork);
                await validator.ResolveAndValidateAsync(
                    command.ProjectId,
                    application.BiddingRoundId.Value,
                    BiddingRoundStageRequirement.ActiveOnly,
                    cancellationToken);
            }

            application.Status = normalizedStatus;
            application.Remarks = command.Request.Remarks;
            application.EvaluatedBy = command.Request.EvaluatedBy ?? "BAC Officer";
            application.EvaluatedAt = DateTime.UtcNow;
            application.UpdatedAt = DateTime.UtcNow;

            unitOfWork.PublicSupplierApplicationRepository.Update(application);
            await unitOfWork.SaveChangesAsync(cancellationToken);

            var submission = application.BiddingRoundId.HasValue
                ? await unitOfWork.BiddingSubmissionRepository.Query()
                    .Include(bs => bs.BidOpeningRecord)
                        .ThenInclude(o => o!.BiddingActivitySchedule)
                    .FirstOrDefaultAsync(
                        bs => bs.ProcurementProjectId == command.ProjectId &&
                              bs.BiddingRoundId == application.BiddingRoundId.Value &&
                              bs.PublicSupplierApplicationId == application.Id &&
                              !bs.IsDeleted,
                        cancellationToken)
                : null;

            var opening = submission?.BidOpeningRecord;
            if (opening != null && submission != null)
            {
                opening.BiddingSubmission ??= submission;
            }

            var isFinancialOpened = !application.BiddingRoundId.HasValue
                ? true
                : confidentialityGuard.IsEnvelope2Accessible(opening);

            var dto = new ProjectSupplierApplicationDto
            {
                Id = application.Id,
                ProjectId = application.ProcurementProjectId,
                BiddingRoundId = application.BiddingRoundId,
                RoundNumber = application.BiddingRound?.RoundNumber,
                Source = "PublicPortal",
                SupplierName = application.CompanyName,
                ContactPerson = application.ContactPerson,
                ContactNumber = application.ContactNumber,
                Email = application.EmailAddress,
                TinNumber = application.TinNumber,
                BusinessAddress = application.BusinessAddress,
                EvaluationStatus = application.Status,
                SubmittedAt = application.SubmittedAt,
                IsFinancialOpened = isFinancialOpened,
                TotalBidAmount = isFinancialOpened ? (submission?.OriginalProposedAmount ?? 0) : null,
                Remarks = application.Remarks,
                EvaluatedBy = application.EvaluatedBy,
                EvaluatedAt = application.EvaluatedAt,
                Documents = application.UploadedDocuments.Select(d =>
                {
                    var envType = d.ChecklistItem != null && d.ChecklistItem.EnvelopeType != 0
                        ? d.ChecklistItem.EnvelopeType
                        : (d.ChecklistItem?.MasterDocumentType?.EnvelopeType ?? 1);

                    return new ApplicationDocumentDto
                    {
                        Id = d.Id,
                        ChecklistItemId = d.ChecklistItemId,
                        Name = d.ChecklistItem?.MasterDocumentType?.Name ?? d.ChecklistItem?.CustomDocumentName ?? d.OriginalFileName,
                        Type = System.IO.Path.GetExtension(d.OriginalFileName).TrimStart('.').ToUpperInvariant(),
                        Size = 0,
                        UploadedAt = d.UploadedAt,
                        Url = envType == 2 && !isFinancialOpened ? null : d.BlobStorageUrl,
                        EnvelopeType = envType
                    };
                }).ToList()
            };

            return ApiResponse<ProjectSupplierApplicationDto>.Success(dto, $"Application marked as {application.Status} successfully.");
        }

        // 2. Check if it's an Internal RFQ Supplier Bid
        var internalBid = await unitOfWork.SupplierBidRepository.Query()
            .Include(b => b.Supplier)
            .Include(b => b.SupplierBidItems)
                .ThenInclude(bi => bi.RFQItem)
            .FirstOrDefaultAsync(b => b.Id == command.ApplicationId && !b.IsDeleted, cancellationToken);

        if (internalBid != null)
        {
            internalBid.Status = normalizedStatus;
            internalBid.Remarks = command.Request.Remarks;
            internalBid.UpdatedAt = DateTime.UtcNow;

            unitOfWork.SupplierBidRepository.Update(internalBid);
            await unitOfWork.SaveChangesAsync(cancellationToken);

            var dto = new ProjectSupplierApplicationDto
            {
                Id = internalBid.Id,
                ProjectId = command.ProjectId,
                Source = "InternalRFQ",
                SupplierName = internalBid.Supplier?.Name ?? "Invited Supplier",
                ContactPerson = internalBid.Supplier?.ContactPerson,
                ContactNumber = internalBid.Supplier?.ContactNumber,
                Email = internalBid.Supplier?.Email,
                TinNumber = internalBid.Supplier?.TINNumber,
                BusinessAddress = internalBid.Supplier?.Address,
                EvaluationStatus = internalBid.Status,
                SubmittedAt = internalBid.SubmittedAt ?? internalBid.CreatedAt,
                TotalBidAmount = internalBid.TotalAmount,
                Remarks = internalBid.Remarks,
                EvaluatedBy = command.Request.EvaluatedBy ?? "BAC Officer",
                EvaluatedAt = DateTime.UtcNow,
                Items = internalBid.SupplierBidItems.Select(it => new SupplierBidItemDto
                {
                    Id = it.Id,
                    RFQItemId = it.RFQItemId,
                    ItemName = it.RFQItem?.ItemNameSnapshot ?? "Item",
                    Quantity = it.RFQItem?.Quantity ?? 1,
                    ABCUnitPrice = it.RFQItem?.UnitPriceSnapshot ?? 0,
                    UnitPrice = it.UnitPrice,
                    TotalPrice = it.TotalPrice,
                    Brand = it.Brand,
                    Model = it.Model,
                    Color = it.Color,
                    BrochureFileUrl = it.BrochureFileUrl,
                    IsResponsive = it.IsResponsive,
                    DisqualificationReason = it.DisqualificationReason,
                    QualityScore = it.QualityScore
                }).ToList()
            };

            return ApiResponse<ProjectSupplierApplicationDto>.Success(dto, $"Supplier bid marked as {internalBid.Status} successfully.");
        }

        throw new NotFoundException("Supplier application or bid not found.");
    }
}

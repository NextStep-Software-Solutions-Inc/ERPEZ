using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Features.Procurement.BidEvaluations.Dtos;
using ERPEZ.Application.Features.Procurement.Projects.Queries.GetProjectSupplierApplications;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Application.Services;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using MediatR;

namespace ERPEZ.Application.Features.Procurement.BidEvaluations.Queries.GetProjectBidEvaluation;

public class GetProjectBidEvaluationQueryHandler(
    IUnitOfWork unitOfWork,
    IEnvelopeConfidentialityGuard? envelopeConfidentialityGuard = null,
    IBiddingRoundContextValidator? roundContextValidator = null)
    : IRequestHandler<GetProjectBidEvaluationQuery, ApiResponse<BiddingEvaluationResponse>>
{
    public async Task<ApiResponse<BiddingEvaluationResponse>> Handle(GetProjectBidEvaluationQuery request, CancellationToken cancellationToken)
    {
        var project = await unitOfWork.ProcurementProjectRepository
            .GetByIdAsync(request.ProjectId, cancellationToken)
            ?? throw new NotFoundException("Procurement project not found.");

        var validator = roundContextValidator ?? new BiddingRoundContextValidator(unitOfWork);
        var round = await validator.ResolveAndValidateAsync(
            request.ProjectId,
            request.BiddingRoundId,
            BiddingRoundStageRequirement.ReadOnly,
            cancellationToken);

        var evaluation = await unitOfWork.BiddingEvaluationRepository
            .GetByRoundIdWithDetailsAsync(request.ProjectId, round.Id, cancellationToken);

        var awardRecommendations = await unitOfWork.BiddingAwardRecommendationRepository
            .FindAllAsync(a => a.ProcurementProjectId == request.ProjectId && a.BiddingRoundId == round.Id && !a.IsDeleted, cancellationToken);

        var awardRec = awardRecommendations.FirstOrDefault();

        var response = new BiddingEvaluationResponse
        {
            Id = evaluation?.Id ?? Guid.Empty,
            ProcurementProjectId = project.Id,
            BiddingRoundId = round.Id,
            RoundNumber = round.RoundNumber,
            ProjectName = project.Title,
            ABC = round.SnapshotABC > 0 ? round.SnapshotABC : project.ABC,
            AwardCriterion = evaluation?.AwardCriterion ?? string.Empty,
            TechnicalWeight = evaluation?.TechnicalWeight,
            FinancialWeight = evaluation?.FinancialWeight,
            Status = evaluation?.Status ?? "Draft",
            EvaluatedById = evaluation?.EvaluatedById,
            EvaluatedByName = evaluation?.EvaluatedByName,
            EvaluatedAt = evaluation?.EvaluatedAt,
            Remarks = evaluation?.Remarks
        };

        if (awardRec != null)
        {
            var winningSupplier = await unitOfWork.SupplierRepository
                .GetByIdAsync(awardRec.WinningSupplierId, cancellationToken);

            // Phase A.2.1b (M-3): Explicitly query BACResolutionRepository so ResolutionNumber is always populated on a fresh DbContext.
            var awardBacRes = (await unitOfWork.BACResolutionRepository
                .FindAllAsync(r => r.ProcurementProjectId == project.Id && r.BiddingAwardRecommendationId == awardRec.Id && !r.IsDeleted, cancellationToken))
                .FirstOrDefault();

            response.AwardRecommendation = new BiddingAwardRecommendationResponse
            {
                Id = awardRec.Id,
                ProcurementProjectId = awardRec.ProcurementProjectId,
                BiddingRoundId = awardRec.BiddingRoundId,
                WinningSupplierId = awardRec.WinningSupplierId,
                WinningSupplierName = winningSupplier?.Name ?? "Winning Supplier",
                BiddingPostQualificationId = awardRec.BiddingPostQualificationId,
                AwardedAmount = awardRec.AwardedAmount,
                AwardCriterion = awardRec.AwardCriterion,
                RecommendedAt = awardRec.RecommendedAt,
                RecommendedById = awardRec.RecommendedById,
                RecommendedByName = awardRec.RecommendedByName,
                Remarks = awardRec.Remarks,
                ResolutionNumber = awardBacRes?.ResolutionNumber
            };
        }

        if (evaluation != null && evaluation.EvaluatedBids.Count > 0)
        {
            response.EvaluatedBids = evaluation.EvaluatedBids
                .OrderBy(b => b.Rank)
                .Select(b =>
                {
                    var supplier = b.Supplier;
                    var opening = b.BidOpeningRecord;
                    var postQual = b.PostQualification;
                    var submission = opening?.BiddingSubmission;
                    var isEnv2Accessible = envelopeConfidentialityGuard != null
                        ? envelopeConfidentialityGuard.IsEnvelope2Accessible(opening)
                        : (opening != null && !opening.IsDeleted &&
                           opening.BiddingActivitySchedule != null && !opening.BiddingActivitySchedule.IsDeleted &&
                           opening.BiddingActivitySchedule.ProcurementProjectId == project.Id &&
                           opening.BiddingActivitySchedule.BiddingRoundId == round.Id &&
                           string.Equals(opening.Envelope1Result, "Passed", StringComparison.OrdinalIgnoreCase) &&
                           opening.Envelope2Opened);
                    var appDocs = submission?.PublicSupplierApplication?.UploadedDocuments;
                    var documents = appDocs?.Select(d =>
                    {
                        var envType = d.ChecklistItem != null && d.ChecklistItem.EnvelopeType != 0
                            ? d.ChecklistItem.EnvelopeType
                            : (d.ChecklistItem?.MasterDocumentType?.EnvelopeType ?? 1);
                        return new ApplicationDocumentDto
                        {
                            Id = d.Id,
                            ChecklistItemId = d.ChecklistItemId,
                            Name = d.ChecklistItem?.MasterDocumentType?.Name ?? d.ChecklistItem?.CustomDocumentName ?? d.OriginalFileName,
                            EnvelopeType = envType,
                            Url = envType == 2 && !isEnv2Accessible ? null : d.BlobStorageUrl,
                            UploadedAt = d.UploadedAt
                        };
                    }).ToList() ?? [];

                    return new BiddingEvaluatedBidResponse
                    {
                        Id = b.Id,
                        BiddingEvaluationId = b.BiddingEvaluationId,
                        BidOpeningRecordId = b.BidOpeningRecordId,
                        SupplierId = b.SupplierId,
                        SupplierName = supplier?.Name ?? "Unknown Supplier",
                        IsFinancialOpened = isEnv2Accessible,
                        OriginalProposedAmount = isEnv2Accessible ? (opening?.BiddingSubmission?.OriginalProposedAmount ?? b.EvaluatedBidPrice) : null,
                        AsReadBidAmount = isEnv2Accessible ? opening?.AsReadBidAmount : null,
                        EvaluatedBidPrice = isEnv2Accessible ? b.EvaluatedBidPrice : null,
                        TechnicalScore = b.TechnicalScore,
                        NormalizedFinancialScore = isEnv2Accessible ? b.NormalizedFinancialScore : null,
                        TotalScore = isEnv2Accessible ? b.TotalScore : null,
                        Rank = b.Rank,
                        Status = b.Status,
                        IsResponsive = b.IsResponsive,
                        NonResponsiveReason = b.NonResponsiveReason,
                        PostQualification = postQual == null ? null : new BiddingPostQualificationResponse
                        {
                            Id = postQual.Id,
                            BiddingEvaluatedBidId = postQual.BiddingEvaluatedBidId,
                            PostQualificationNoticeSentAt = postQual.PostQualificationNoticeSentAt,
                            DocsReceivedDate = postQual.DocsReceivedDate,
                            TargetDeadlineDate = postQual.TargetDeadlineDate,
                            Passed = postQual.Passed,
                            Status = postQual.Status,
                            Findings = postQual.Findings,
                            VerifiedById = postQual.VerifiedById,
                            VerifiedByName = postQual.VerifiedByName,
                            CompletedAt = postQual.CompletedAt
                        },
                        Documents = documents
                    };
                }).ToList();
        }
        else
        {
            // If evaluation hasn't been executed yet, list passing opened bids in draft format for this round only
            var submissions = await unitOfWork.BiddingSubmissionRepository
                .GetByRoundIdWithDetailsAsync(request.ProjectId, round.Id, cancellationToken);

            var passingSubmissions = submissions
                .Where(s => envelopeConfidentialityGuard != null
                    ? envelopeConfidentialityGuard.IsEnvelope2Accessible(s.BidOpeningRecord)
                    : (s.BidOpeningRecord != null && !s.BidOpeningRecord.IsDeleted &&
                       s.BidOpeningRecord.BiddingActivitySchedule != null && !s.BidOpeningRecord.BiddingActivitySchedule.IsDeleted &&
                       s.BidOpeningRecord.BiddingActivitySchedule.ProcurementProjectId == project.Id &&
                       s.BidOpeningRecord.BiddingActivitySchedule.BiddingRoundId == round.Id &&
                       string.Equals(s.BidOpeningRecord.Envelope1Result, "Passed", StringComparison.OrdinalIgnoreCase) &&
                       s.BidOpeningRecord.Envelope2Opened))
                .ToList();

            response.EvaluatedBids = passingSubmissions.Select((s, index) => new BiddingEvaluatedBidResponse
            {
                Id = Guid.Empty,
                BiddingEvaluationId = Guid.Empty,
                BidOpeningRecordId = s.BidOpeningRecord!.Id,
                SupplierId = s.SupplierId,
                SupplierName = s.Supplier?.Name ?? "Registered Bidder",
                IsFinancialOpened = true,
                OriginalProposedAmount = s.OriginalProposedAmount,
                AsReadBidAmount = s.BidOpeningRecord.AsReadBidAmount,
                EvaluatedBidPrice = s.BidOpeningRecord.AsReadBidAmount ?? s.OriginalProposedAmount,
                Rank = index + 1,
                Status = "Ranked",
                IsResponsive = true,
                Documents = s.PublicSupplierApplication?.UploadedDocuments?.Select(d =>
                {
                    var envType = d.ChecklistItem != null && d.ChecklistItem.EnvelopeType != 0
                        ? d.ChecklistItem.EnvelopeType
                        : (d.ChecklistItem?.MasterDocumentType?.EnvelopeType ?? 1);
                    return new ApplicationDocumentDto
                    {
                        Id = d.Id,
                        ChecklistItemId = d.ChecklistItemId,
                        Name = d.ChecklistItem?.MasterDocumentType?.Name ?? d.ChecklistItem?.CustomDocumentName ?? d.OriginalFileName,
                        EnvelopeType = envType,
                        Url = d.BlobStorageUrl,
                        UploadedAt = d.UploadedAt
                    };
                }).ToList() ?? []
            }).ToList();
        }

        return ApiResponse<BiddingEvaluationResponse>.Success(response);
    }
}

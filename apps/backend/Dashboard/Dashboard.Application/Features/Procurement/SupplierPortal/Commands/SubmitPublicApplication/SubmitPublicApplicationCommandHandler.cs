using System.Data.Common;
using System.Net.Sockets;
using ERPEZ.Application.Interfaces;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Application.Options;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Entities.Storage;
using ERPEZ.Domain.Enums;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ERPEZ.Application.Features.Procurement.SupplierPortal.Commands.SubmitPublicApplication;

public class SubmitPublicApplicationCommandHandler(
    IUnitOfWork unitOfWork,
    IFileStorageService fileStorageService,
    IFileRegistryService? fileRegistryService = null,
    IOptions<FileRegistryOptions>? fileRegistryOptions = null,
    IFileAccessPolicyService? fileAccessPolicyService = null)
    : IRequestHandler<SubmitPublicApplicationCommand, ApiResponse<Guid>>
{
    public async Task<ApiResponse<Guid>> Handle(
        SubmitPublicApplicationCommand request, CancellationToken cancellationToken)
    {
        // ── 1. LOAD PROJECT (with schedules + PBD gate) ───────────────────────────
        var project = await unitOfWork.ProcurementProjectRepository
            .GetWithPublicDetailsByIdAsync(request.ProjectId, cancellationToken);

        if (project == null)
        {
            var rfq = await unitOfWork.RFQRepository.Query()
                .Include(r => r.RFQSuppliers)
                .Include(r => r.RFQItems)
                .FirstOrDefaultAsync(r => r.Id == request.ProjectId && !r.IsDeleted, cancellationToken);

            if (rfq == null)
                throw new NotFoundException("Project not found.");

            if (rfq.Status != StatusEnum.Approved)
                throw new ForbiddenException("This RFQ is not currently accepting public applications.");

            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            if (rfq.Deadline.HasValue && rfq.Deadline.Value < today)
                throw new ForbiddenException("The submission deadline for this RFQ has passed.");

            // Find or create supplier
            var trimmedTinRfq = request.TinNumber.Trim();
            var rfqSupplierRecord = await unitOfWork.SupplierRepository.Query()
                .Include(s => s.SupplierRequirements)
                .FirstOrDefaultAsync(s => s.TINNumber == trimmedTinRfq && !s.IsDeleted, cancellationToken);

            if (rfqSupplierRecord == null)
            {
                var defaultCategory = await unitOfWork.SupplierCategoryRepository.FindAsync(
                    c => !c.IsDeleted, cancellationToken);

                rfqSupplierRecord = new ERPEZ.Domain.Entities.Planning.Supplier
                {
                    Id = Guid.NewGuid(),
                    Name = request.CompanyName.Trim(),
                    TINNumber = trimmedTinRfq,
                    BusinessPermitNo = $"BP-PORTAL-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}",
                    SupplierCategoryId = defaultCategory?.Id ?? Guid.Empty,
                    ContactPerson = request.ContactPerson.Trim(),
                    ContactNumber = request.ContactNumber.Trim(),
                    Email = request.EmailAddress.Trim(),
                    Address = request.BusinessAddress.Trim(),
                    Status = "Pending",
                    IsBlocked = false,
                    CreatedAt = DateTime.UtcNow,
                    CreatedBy = "PublicPortal"
                };
                await unitOfWork.SupplierRepository.AddAsync(rfqSupplierRecord, cancellationToken);
            }
            else
            {
                // Guard against duplicate submission for the same RFQ
                var existingBid = await unitOfWork.SupplierBidRepository.FindAsync(
                    b => b.RFQId == rfq.Id && b.SupplierId == rfqSupplierRecord.Id && !b.IsDeleted,
                    cancellationToken);

                if (existingBid != null)
                {
                    throw new FluentValidation.ValidationException(
                        "An application/quotation with this TIN number has already been submitted for this RFQ.");
                }
            }

            // Promote uploaded documents (temp -> permanent storage) and attach as SupplierRequirements
            // Pre-validate all public upload tokens before claiming/staging any file (WP-0.3A.1 H2)
            await PreValidateAllPublicUploadsAsync(request, cancellationToken);

            var rfqStagedPromotions = new List<StagedFilePromotion>();
            var rfqDbCommitted = false;
            var rfqDbCommitUncertain = false;
            var newBidId = Guid.NewGuid();
            Guid? committedBidId = null;
            try
            {
                string? quotationUrl = null;
                if (request.Documents != null && request.Documents.Count > 0)
                {
                    foreach (var doc in request.Documents)
                    {
                        (string Url, string OriginalFileName) promoted;
                        try
                        {
                            promoted = await StagePublicDocumentAsync(
                                doc.FileId,
                                doc.UploadToken,
                                request.ProjectId,
                                FileAccessScope.BidSubmissionEnvelope1,
                                FileConfidentialityLevel.Confidential,
                                "SupplierRequirement",
                                newBidId,
                                rfqStagedPromotions,
                                cancellationToken);
                        }
                        catch (FileNotFoundException)
                        {
                            throw new FluentValidation.ValidationException(
                                $"Uploaded file with ID '{doc.FileId}' was not found or has expired. Please re-upload and try again.");
                        }

                        string docName;
                    if (doc.ChecklistItemId == Guid.Parse("00000000-0000-0000-0000-000000000001"))
                        docName = "Valid Mayor's / Business Permit";
                    else if (doc.ChecklistItemId == Guid.Parse("00000000-0000-0000-0000-000000000002"))
                        docName = "PhilGEPS Registration Certificate";
                    else if (doc.ChecklistItemId == Guid.Parse("00000000-0000-0000-0000-000000000003"))
                        docName = "Omnibus Sworn Statement (GPPB Prescribed Form)";
                    else if (doc.ChecklistItemId == rfq.Id)
                    {
                        docName = $"Price Quotation Form - {rfq.RFQNumber}";
                        quotationUrl = promoted.Url;
                    }
                    else
                    {
                        docName = !string.IsNullOrWhiteSpace(promoted.OriginalFileName)
                            ? promoted.OriginalFileName
                            : "Quotation Attachment";
                    }

                    var req = new ERPEZ.Domain.Entities.Planning.SupplierRequirement
                    {
                        Id = Guid.NewGuid(),
                        SupplierId = rfqSupplierRecord.Id,
                        RequirementName = docName,
                        Url = promoted.Url,
                        IsVerified = false,
                        CreatedAt = DateTime.UtcNow,
                        CreatedBy = "PublicPortal"
                    };
                    rfqSupplierRecord.SupplierRequirements.Add(req);
                    await unitOfWork.SupplierRequirementRepository.AddAsync(req, cancellationToken);
                }
            }

            // Register supplier under RFQ invited/participating suppliers if not already present
            if (!rfq.RFQSuppliers.Any(s => s.SupplierId == rfqSupplierRecord.Id))
            {
                var rfqSupplier = new RFQSupplier
                {
                    Id = Guid.NewGuid(),
                    RFQId = rfq.Id,
                    SupplierId = rfqSupplierRecord.Id,
                    InvitedAt = DateTime.UtcNow,
                    CreatedAt = DateTime.UtcNow,
                    CreatedBy = "PublicPortal"
                };
                rfq.RFQSuppliers.Add(rfqSupplier);
                await unitOfWork.RFQSupplierRepository.AddAsync(rfqSupplier, cancellationToken);
            }

            // Create SupplierBid for the RFQ
            var itemBidsDict = request.ItemBids?.ToDictionary(ib => ib.RFQItemId) ?? new Dictionary<Guid, PublicItemBidDto>();

            // Calculate total quoted amount with standard financial centavo rounding
            decimal totalQuoted = 0m;
            if (request.ProposedBidAmount.HasValue && request.ProposedBidAmount.Value > 0)
            {
                totalQuoted = Math.Round(request.ProposedBidAmount.Value, 2, MidpointRounding.AwayFromZero);
            }
            else if (itemBidsDict.Count > 0)
            {
                totalQuoted = rfq.RFQItems
                    .Where(item => !item.IsDeleted && itemBidsDict.ContainsKey(item.Id))
                    .Sum(item => Math.Round(itemBidsDict[item.Id].UnitPrice * item.Quantity, 2, MidpointRounding.AwayFromZero));
            }

            totalQuoted = Math.Round(totalQuoted, 2, MidpointRounding.AwayFromZero);
            var rfqCeiling = Math.Round(rfq.TotalAmount, 2, MidpointRounding.AwayFromZero);

            if (totalQuoted > 0 && rfqCeiling > 0 && totalQuoted > rfqCeiling)
            {
                throw new FluentValidation.ValidationException(
                    $"Your total quoted bid (₱{totalQuoted:N2}) exceeds the Approved Budget for the Contract (₱{rfqCeiling:N2}). Under the New Government Procurement Act (NGPA / RA 12009) and applicable rules, bids exceeding the ABC cannot be accepted.");
            }

            var bidItems = new List<SupplierBidItem>();
            foreach (var item in rfq.RFQItems.Where(item => !item.IsDeleted))
            {
                itemBidsDict.TryGetValue(item.Id, out var itemBid);
                string? itemBrochureUrl = quotationUrl;

                if (itemBid?.BrochureFileId != null)
                {
                    try
                    {
                        var promotedBrochure = await StagePublicDocumentAsync(
                            itemBid.BrochureFileId.Value,
                            itemBid.BrochureUploadToken,
                            request.ProjectId,
                            FileAccessScope.BidSubmissionEnvelope1,
                            FileConfidentialityLevel.Confidential,
                            "SupplierBidItem",
                            newBidId,
                            rfqStagedPromotions,
                            cancellationToken);
                        itemBrochureUrl = promotedBrochure.Url;
                    }
                    catch (FileNotFoundException)
                    {
                        // Fall back to quotationUrl if brochure promotion fails
                    }
                }

                var unitPrice = Math.Round(itemBid?.UnitPrice ?? 0m, 2, MidpointRounding.AwayFromZero);
                var lineTotal = Math.Round(unitPrice * item.Quantity, 2, MidpointRounding.AwayFromZero);
                bidItems.Add(new SupplierBidItem
                {
                    Id = Guid.NewGuid(),
                    RFQItemId = item.Id,
                    UnitPrice = unitPrice,
                    TotalPrice = lineTotal,
                    Brand = itemBid?.Brand,
                    Model = itemBid?.Model,
                    Color = itemBid?.Color,
                    IsResponsive = true,
                    BrochureFileUrl = itemBrochureUrl,
                    CreatedAt = DateTime.UtcNow,
                    CreatedBy = "PublicPortal"
                });
            }

            var newBid = new SupplierBid
            {
                Id = newBidId,
                RFQId = rfq.Id,
                SupplierId = rfqSupplierRecord.Id,
                SubmissionType = "PublicPortal",
                Status = "Submitted",
                SubmittedAt = DateTime.UtcNow,
                Remarks = request.Remarks ?? $"Applied via BAC Public Portal ({request.CompanyName.Trim()})",
                TotalAmount = totalQuoted,
                DeliveryPeriod = request.DeliveryPeriod ?? rfq.DeliveryPeriod,
                PaymentTerms = request.PaymentTerms,
                WarrantyTerms = request.WarrantyTerms,
                ValidityPeriodDays = request.ValidityPeriodDays,
                CreatedAt = DateTime.UtcNow,
                CreatedBy = "PublicPortal",
                SupplierBidItems = bidItems
            };

            foreach (var bi in bidItems)
            {
                bi.SupplierBidId = newBid.Id;
            }

                await unitOfWork.SupplierBidRepository.AddAsync(newBid, cancellationToken);
                try
                {
                    await unitOfWork.SaveChangesAsync(cancellationToken);
                    rfqDbCommitted = true;
                    committedBidId = newBid.Id;
                }
                catch (Exception saveEx) when (IsUncertainCommitException(saveEx))
                {
                    rfqDbCommitUncertain = true;
                    throw;
                }
            }
            catch
            {
                // WP-0.3A.3 R1-1: Never destructively compensate if DB commit succeeded or its outcome is uncertain.
                if (!rfqDbCommitted && !rfqDbCommitUncertain && rfqStagedPromotions.Count > 0 && fileRegistryService != null)
                {
                    await fileRegistryService.CompensateStagedPromotionsAsync(rfqStagedPromotions, cancellationToken);
                }
                throw;
            }

            // Finalize AFTER DB commit succeeds; finalization failure must NOT undo or delete committed bid files.
            if (rfqStagedPromotions.Count > 0 && fileRegistryService != null)
            {
                try
                {
                    await fileRegistryService.FinalizeStagedPromotionsAsync(rfqStagedPromotions, cancellationToken);
                }
                catch
                {
                    // Leave PendingPromotion rows intact for RecoverIncompletePromotionsAsync to finalize safely.
                }
            }

            return ApiResponse<Guid>.Success(committedBidId!.Value, "Your application/quotation has been submitted successfully.");
        }

        var roundValidator = new ERPEZ.Application.Services.BiddingRoundContextValidator(unitOfWork);
        var hasRounds = project.BiddingRounds.Any(r => !r.IsDeleted);
        var isCompetitive = roundValidator.IsCompetitiveBiddingMode(project.ProcurementMode?.Name);
        var activeRound = (request.BiddingRoundId.HasValue || hasRounds || isCompetitive)
            ? await roundValidator.ResolveForPublicPortalAsync(request.ProjectId, request.BiddingRoundId, cancellationToken)
            : null;

        var allowedFallbackStatuses = new[] { "Open", "ClosingSoon", "Published", "ROUTED_TO_PORTAL", "Active", "Posted" };
        var isPubliclyVisible = ERPEZ.Application.Services.BiddingRoundContextValidator.IsPubliclyVisibleForPortal(
            project, activeRound, isCompetitive, allowedFallbackStatuses);

        if (!isPubliclyVisible)
            throw new ForbiddenException(
                "This project is not currently accepting public applications.");

        // ── 2. DEADLINE ENFORCEMENT ───────────────────────────────────────────────
        var submissionSchedule = project.BiddingActivitySchedules
            .FirstOrDefault(s => !s.IsDeleted &&
                                 s.ProcurementActivityType?.SystemRole == ProcurementActivitySystemRole.SubmissionOpeningOfBids &&
                                 (activeRound == null || s.BiddingRoundId == activeRound.Id));

        var submissionDeadline = submissionSchedule != null
            ? (submissionSchedule.EndDate != default ? submissionSchedule.EndDate : submissionSchedule.StartDate)
            : (DateTime?)null;

        if (submissionDeadline.HasValue && DateTime.UtcNow > submissionDeadline.Value)
            throw new ForbiddenException(
                $"The submission deadline was {submissionDeadline.Value:MMMM dd, yyyy 'at' hh:mm tt} UTC. " +
                "This project is no longer accepting applications.");

        if (project.Status == "Closed")
            throw new ForbiddenException(
                "This project is closed and no longer accepting applications.");

        // ── 3. CHECKLIST VALIDATION ───────────────────────────────────────────────
        var requiredItemIds = (await unitOfWork.ProjectDocumentChecklistRepository
            .GetByProjectIdAsync(request.ProjectId, cancellationToken))
            .Where(c => c.IsRequired)
            .Select(c => c.Id)
            .ToList();

        var submittedItemIds = request.Documents.Select(d => d.ChecklistItemId).ToHashSet();
        var missingItems     = requiredItemIds.Except(submittedItemIds).ToList();

        if (missingItems.Count != 0)
            throw new FluentValidation.ValidationException(
                "Missing required documents. Please upload all required checklist items.");

        // ── 3b. DUPLICATE SUBMISSION GUARD ───────────────────────────────────────
        var trimmedTin = request.TinNumber.Trim();
        var isDuplicate = activeRound != null
            ? await unitOfWork.PublicSupplierApplicationRepository
                .ExistsInRoundAsync(project.TenantId, activeRound.Id, trimmedTin, cancellationToken)
            : await unitOfWork.PublicSupplierApplicationRepository
                .ExistsWithoutRoundAsync(project.TenantId, request.ProjectId, trimmedTin, cancellationToken);

        if (isDuplicate)
            throw new FluentValidation.ValidationException(
                "An application with this TIN number has already been submitted for this project.");

        // ── 3c. FIND OR CREATE SUPPLIER MASTER RECORD ─────────────────────────────
        var supplier = await unitOfWork.SupplierRepository.FindAsync(
            s => s.TINNumber == trimmedTin && !s.IsDeleted, cancellationToken);

        if (supplier == null)
        {
            var defaultCategory = await unitOfWork.SupplierCategoryRepository.FindAsync(
                c => !c.IsDeleted, cancellationToken);

            supplier = new ERPEZ.Domain.Entities.Planning.Supplier
            {
                Id = Guid.NewGuid(),
                Name = request.CompanyName.Trim(),
                TINNumber = trimmedTin,
                BusinessPermitNo = $"BP-PORTAL-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}",
                SupplierCategoryId = defaultCategory?.Id ?? Guid.Empty,
                ContactPerson = request.ContactPerson.Trim(),
                ContactNumber = request.ContactNumber.Trim(),
                Email = request.EmailAddress.Trim(),
                Address = request.BusinessAddress.Trim(),
                Status = "Pending",
                IsBlocked = false,
                CreatedAt = DateTime.UtcNow,
                CreatedBy = "PublicPortal"
            };
            await unitOfWork.SupplierRepository.AddAsync(supplier, cancellationToken);
        }

        // ── 4. PRE-PROMOTION BUSINESS & TOKEN VALIDATIONS (WP-0.3A.1 H2) ─────────
        // Execute ALL business validations (ABC ceiling, duplicate bid checks, and token pre-checks)
        // BEFORE claiming or promoting any file so validation failures never leave orphaned permanent blobs.
        var effectiveAbc = activeRound?.SnapshotABC ?? project.ABC;
        if (request.ProposedBidAmount.HasValue && effectiveAbc > 0)
        {
            var roundedProposed = Math.Round(request.ProposedBidAmount.Value, 2, MidpointRounding.AwayFromZero);
            var roundedAbc = Math.Round(effectiveAbc, 2, MidpointRounding.AwayFromZero);
            if (roundedProposed > roundedAbc)
            {
                throw new FluentValidation.ValidationException(
                    $"Your proposed bid amount (₱{roundedProposed:N2}) exceeds the Approved Budget for the Contract (₱{roundedAbc:N2}). Under the New Government Procurement Act (NGPA / RA 12009) and applicable rules, bids exceeding the ABC cannot be accepted.");
            }
        }

        var modeName = (activeRound?.SnapshotProcurementModeName ?? project.ProcurementMode?.Name)?.ToLowerInvariant() ?? string.Empty;
        var isCompetitiveBidding = (modeName.Contains("competitive") || modeName.Contains("public bidding") || modeName.Contains("bidding"))
            && !modeName.Contains("small value")
            && !modeName.Contains("svp");

        if (isCompetitiveBidding)
        {
            var targetRoundId = activeRound!.Id;
            var existingSubmission = await unitOfWork.BiddingSubmissionRepository.FindAsync(
                bs => bs.ProcurementProjectId == request.ProjectId && bs.BiddingRoundId == targetRoundId && bs.SupplierId == supplier.Id && !bs.IsDeleted,
                cancellationToken);

            if (existingSubmission != null)
            {
                throw new FluentValidation.ValidationException(
                    "A bidding submission has already been registered for this supplier under this bidding round.");
            }
        }

        await PreValidateAllPublicUploadsAsync(request, cancellationToken);

        // ── 4b. BUILD APPLICATION HEADER ──────────────────────────────────────────
        var application = new PublicSupplierApplication
        {
            Id                   = Guid.NewGuid(),
            TenantId             = project.TenantId,
            ProcurementProjectId = request.ProjectId,
            BiddingRoundId       = activeRound?.Id,
            CompanyName          = request.CompanyName.Trim(),
            ContactPerson        = request.ContactPerson.Trim(),
            EmailAddress         = request.EmailAddress.Trim(),
            ContactNumber        = request.ContactNumber.Trim(),
            TinNumber            = trimmedTin,
            BusinessAddress      = request.BusinessAddress.Trim(),
            Status               = "Submitted",
            SubmittedAt          = DateTime.UtcNow,
            CreatedAt            = DateTime.UtcNow,
            CreatedBy            = "PublicPortal"
        };

        // ── 5. RECOVERABLE TWO-PHASE FILE STAGING & PERSISTENCE ───────────────────
        var stagedPromotions = new List<StagedFilePromotion>();
        var dbCommitted = false;
        var dbCommitUncertain = false;
        try
        {
            foreach (var doc in request.Documents)
            {
                (string Url, string OriginalFileName) promoted;
                try
                {
                    var checklistItem = project.ProjectDocumentChecklists?.FirstOrDefault(c => c.Id == doc.ChecklistItemId);
                    var isEnvelope2 = checklistItem?.EnvelopeType == 2;
                    promoted = await StagePublicDocumentAsync(
                        doc.FileId,
                        doc.UploadToken,
                        request.ProjectId,
                        isEnvelope2 ? FileAccessScope.BidSubmissionEnvelope2 : FileAccessScope.BidSubmissionEnvelope1,
                        isEnvelope2 ? FileConfidentialityLevel.SealedFinancialBid : FileConfidentialityLevel.Confidential,
                        "ApplicationUploadedDocument",
                        application.Id,
                        stagedPromotions,
                        cancellationToken);
                }
                catch (FileNotFoundException)
                {
                    throw new FluentValidation.ValidationException(
                        $"Uploaded file with ID '{doc.FileId}' was not found or has expired. Please re-upload and try again.");
                }

                application.UploadedDocuments.Add(new ApplicationUploadedDocument
                {
                    Id               = Guid.NewGuid(),
                    TenantId         = project.TenantId,
                    ApplicationId    = application.Id,
                    ChecklistItemId  = doc.ChecklistItemId,
                    BlobStorageUrl   = promoted.Url,
                    OriginalFileName = promoted.OriginalFileName,
                    UploadedAt       = DateTime.UtcNow,
                    CreatedAt        = DateTime.UtcNow,
                    CreatedBy        = "PublicPortal"
                });
            }

            // ── 6. CONDITIONAL BIDDING SUBMISSION (Competitive / Public Bidding Only) ──
            if (isCompetitiveBidding)
            {

            var biddingSubmission = new BiddingSubmission
            {
                Id                          = Guid.NewGuid(),
                TenantId                    = project.TenantId,
                ProcurementProjectId        = request.ProjectId,
                BiddingRoundId              = activeRound!.Id,
                SupplierId                  = supplier.Id,
                PublicSupplierApplicationId = application.Id,
                OriginalProposedAmount      = request.ProposedBidAmount ?? 0m,
                BidSecurityType             = request.BidSecurityType ?? "Bid Securing Declaration",
                BidSecurityAmount           = request.BidSecurityAmount,
                BidSecurityNumber           = request.BidSecurityNumber,
                BidSecurityValidityDays     = request.BidSecurityValidityDays,
                SubmissionType              = "Electronic",
                SubmittedAt                 = application.SubmittedAt,
                Remarks                     = request.Remarks,
                CreatedAt                   = DateTime.UtcNow,
                CreatedBy                   = "PublicPortal"
            };

            var itemBidsList = request.ItemBids ?? new List<PublicItemBidDto>();
            var itemBidsDict = itemBidsList.ToDictionary(ib => ib.RFQItemId);

            if (project.ConsolidatedPRId.HasValue && itemBidsDict.Count > 0)
            {
                var cpr = await unitOfWork.ConsolidatedPRRepository
                    .GetCPRWithDetailsAsync(project.ConsolidatedPRId.Value, cancellationToken);

                if (cpr?.ConsolidatedPRItems != null && cpr.ConsolidatedPRItems.Any())
                {
                    decimal totalCalculatedAmount = 0m;
                    var submissionItems = new List<BiddingSubmissionItem>();

                    foreach (var cprItem in cpr.ConsolidatedPRItems.Where(ci => !ci.IsDeleted && ci.PRItem != null))
                    {
                        if (itemBidsDict.TryGetValue(cprItem.Id, out var itemBid))
                        {
                            if (itemBid.UnitPrice < 0)
                            {
                                throw new FluentValidation.ValidationException($"Unit price for item '{cprItem.PRItem.Name}' cannot be negative.");
                            }

                            var qty = cprItem.PRItem.RequestedQuantity;
                            var uom = cprItem.PRItem.PPMPItem?.Unit ?? "Unit";
                            var unitPrice = Math.Round(itemBid.UnitPrice, 2, MidpointRounding.AwayFromZero);
                            var lineTotal = Math.Round(unitPrice * qty, 2, MidpointRounding.AwayFromZero);
                            totalCalculatedAmount += lineTotal;

                            submissionItems.Add(new BiddingSubmissionItem
                            {
                                Id = Guid.NewGuid(),
                                BiddingSubmissionId = biddingSubmission.Id,
                                ProcurementProjectItemId = cprItem.Id,
                                Quantity = qty,
                                Uom = uom,
                                UnitPrice = unitPrice,
                                TotalPrice = lineTotal,
                                Brand = itemBid.Brand,
                                Model = itemBid.Model,
                                CreatedAt = DateTime.UtcNow,
                                CreatedBy = "PublicPortal"
                            });
                        }
                    }

                    if (submissionItems.Count > 0)
                    {
                        biddingSubmission.OriginalProposedAmount = Math.Round(totalCalculatedAmount, 2, MidpointRounding.AwayFromZero);
                        biddingSubmission.BiddingSubmissionItems = submissionItems;
                    }
                }
            }

            var finalProposedAmount = Math.Round(biddingSubmission.OriginalProposedAmount, 2, MidpointRounding.AwayFromZero);
            var projectAbcCeiling = Math.Round(effectiveAbc, 2, MidpointRounding.AwayFromZero);
            if (projectAbcCeiling > 0 && finalProposedAmount > projectAbcCeiling)
            {
                throw new FluentValidation.ValidationException(
                    $"Your total bid amount (₱{finalProposedAmount:N2}) exceeds the Approved Budget for the Contract (₱{projectAbcCeiling:N2}). Under the New Government Procurement Act (NGPA / RA 12009) and applicable rules, bids exceeding the ABC cannot be accepted.");
            }

            await unitOfWork.BiddingSubmissionRepository.AddAsync(biddingSubmission, cancellationToken);
        }
        else
        {
            // ── 6b. CONDITIONAL RFQ BID SUBMISSION (SVP / Alternative Methods with Associated RFQ) ──
            var associatedRfq = await unitOfWork.RFQRepository.Query()
                .Include(r => r.RFQSuppliers)
                .Include(r => r.RFQItems)
                .FirstOrDefaultAsync(r =>
                    (project.ConsolidatedPRId.HasValue && r.ConsolidatedPRId == project.ConsolidatedPRId.Value)
                    || (project.ContractNo != null && r.RFQNumber.Contains(project.ContractNo))
                    || (project.ContractNo != null && r.TracingNumber.Contains(project.ContractNo)),
                    cancellationToken);

            if (associatedRfq != null)
            {
                if (!associatedRfq.RFQSuppliers.Any(s => s.SupplierId == supplier.Id))
                {
                    var rfqSupplier = new RFQSupplier
                    {
                        Id = Guid.NewGuid(),
                        RFQId = associatedRfq.Id,
                        SupplierId = supplier.Id,
                        InvitedAt = DateTime.UtcNow,
                        CreatedAt = DateTime.UtcNow,
                        CreatedBy = "PublicPortal"
                    };
                    associatedRfq.RFQSuppliers.Add(rfqSupplier);
                    await unitOfWork.RFQSupplierRepository.AddAsync(rfqSupplier, cancellationToken);
                }

                // Guard against duplicate bid for the same associated RFQ
                var existingRfqBid = await unitOfWork.SupplierBidRepository.FindAsync(
                    b => b.RFQId == associatedRfq.Id && b.SupplierId == supplier.Id && !b.IsDeleted,
                    cancellationToken);

                if (existingRfqBid != null)
                {
                    throw new FluentValidation.ValidationException(
                        "An application/quotation has already been submitted for the RFQ associated with this project.");
                }

                var itemBidsDict = request.ItemBids?.ToDictionary(ib => ib.RFQItemId) ?? new Dictionary<Guid, PublicItemBidDto>();
                decimal totalQuoted = request.ProposedBidAmount ?? 0m;
                if (totalQuoted == 0 && itemBidsDict.Count > 0)
                {
                    totalQuoted = associatedRfq.RFQItems
                        .Where(item => !item.IsDeleted && itemBidsDict.ContainsKey(item.Id))
                        .Sum(item => itemBidsDict[item.Id].UnitPrice * item.Quantity);
                }

                var bidItems = new List<SupplierBidItem>();
                foreach (var item in associatedRfq.RFQItems.Where(item => !item.IsDeleted))
                {
                    itemBidsDict.TryGetValue(item.Id, out var itemBid);
                    string? itemBrochureUrl = null;
                    if (itemBid?.BrochureFileId != null)
                    {
                        try
                        {
                            var promotedBrochure = await StagePublicDocumentAsync(
                                itemBid.BrochureFileId.Value,
                                itemBid.BrochureUploadToken,
                                request.ProjectId,
                                FileAccessScope.BidSubmissionEnvelope1,
                                FileConfidentialityLevel.Confidential,
                                "SupplierBidItem",
                                application.Id,
                                stagedPromotions,
                                cancellationToken);
                            itemBrochureUrl = promotedBrochure.Url;
                        }
                        catch (FileNotFoundException) { }
                    }

                    var unitPrice = itemBid?.UnitPrice ?? 0m;
                    bidItems.Add(new SupplierBidItem
                    {
                        Id = Guid.NewGuid(),
                        RFQItemId = item.Id,
                        UnitPrice = unitPrice,
                        TotalPrice = unitPrice * item.Quantity,
                        Brand = itemBid?.Brand,
                        Model = itemBid?.Model,
                        Color = itemBid?.Color,
                        IsResponsive = true,
                        BrochureFileUrl = itemBrochureUrl,
                        CreatedAt = DateTime.UtcNow,
                        CreatedBy = "PublicPortal"
                    });
                }

                var newBid = new SupplierBid
                {
                    Id = Guid.NewGuid(),
                    RFQId = associatedRfq.Id,
                    SupplierId = supplier.Id,
                    SubmissionType = "PublicPortal",
                    Status = "Submitted",
                    SubmittedAt = application.SubmittedAt,
                    Remarks = request.Remarks ?? $"Applied via BAC Public Portal ({request.CompanyName.Trim()})",
                    TotalAmount = totalQuoted,
                    DeliveryPeriod = request.DeliveryPeriod ?? associatedRfq.DeliveryPeriod,
                    PaymentTerms = request.PaymentTerms,
                    WarrantyTerms = request.WarrantyTerms,
                    ValidityPeriodDays = request.ValidityPeriodDays,
                    CreatedAt = DateTime.UtcNow,
                    CreatedBy = "PublicPortal",
                    SupplierBidItems = bidItems
                };

                foreach (var bi in bidItems)
                {
                    bi.SupplierBidId = newBid.Id;
                }

                await unitOfWork.SupplierBidRepository.AddAsync(newBid, cancellationToken);
            }
        }

            // ── 7. PERSIST ALL IN ONE TRANSACTION ────────────────────────────────────
            await unitOfWork.PublicSupplierApplicationRepository.AddAsync(application, cancellationToken);
            try
            {
                await unitOfWork.SaveChangesAsync(cancellationToken);
                dbCommitted = true;
            }
            catch (Exception saveEx) when (IsUncertainCommitException(saveEx))
            {
                dbCommitUncertain = true;
                throw;
            }
        }
        catch
        {
            // WP-0.3A.3 R1-1: Compensate ONLY when DB commit definitely did not occur.
            // If DB commit succeeded or is uncertain, leave PendingPromotion intact for RecoverIncompletePromotionsAsync.
            if (!dbCommitted && !dbCommitUncertain && stagedPromotions.Count > 0 && fileRegistryService != null)
            {
                await fileRegistryService.CompensateStagedPromotionsAsync(stagedPromotions, cancellationToken);
            }
            throw;
        }

        // ── 8. FINALIZE STAGED PROMOTIONS (PendingPromotion -> Permanent) ────────
        // Executed strictly AFTER DB commit; exceptions here never delete files or undo the committed application.
        if (stagedPromotions.Count > 0 && fileRegistryService != null)
        {
            try
            {
                await fileRegistryService.FinalizeStagedPromotionsAsync(stagedPromotions, cancellationToken);
            }
            catch
            {
                // Leave PendingPromotion rows intact for RecoverIncompletePromotionsAsync to finalize safely.
            }
        }

        return ApiResponse<Guid>.Success(application.Id, "Your application has been submitted successfully.");
    }

    /// <summary>
    /// Classifies whether a SaveChangesAsync exception represents a genuinely uncertain commit outcome
    /// (transport/socket/timeout/transient connection failure) vs. a deterministic DB rejection (constraint/validation/abort).
    /// Traverses the full InnerException / AggregateException chain (WP-0.3A.3b R1-1a).
    /// </summary>
    public static bool IsUncertainCommitException(Exception ex)
    {
        var sawTransportOrTransient = false;
        var queue = new Queue<Exception>();
        queue.Enqueue(ex);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();

            if (current is AggregateException agg)
            {
                foreach (var inner in agg.InnerExceptions)
                    queue.Enqueue(inner);
            }
            else if (current.InnerException != null)
            {
                queue.Enqueue(current.InnerException);
            }

            // Deterministic SQL state rejections (22xxx data, 23xxx integrity constraint, 40xxx rollback/deadlock, 42xxx syntax/access)
            // prove the database aborted the transaction and did NOT commit.
            if (current is DbException dbEx)
            {
                var sqlState = dbEx.SqlState;
                if (!string.IsNullOrEmpty(sqlState))
                {
                    if (sqlState.StartsWith("22", StringComparison.Ordinal) ||
                        sqlState.StartsWith("23", StringComparison.Ordinal) ||
                        sqlState.StartsWith("40", StringComparison.Ordinal) ||
                        sqlState.StartsWith("42", StringComparison.Ordinal))
                    {
                        return false;
                    }

                    // Class 08 (Connection Exception) or Class 57 (Operator Intervention / crash shutdown)
                    if (sqlState.StartsWith("08", StringComparison.Ordinal) ||
                        sqlState.StartsWith("57", StringComparison.Ordinal))
                    {
                        sawTransportOrTransient = true;
                    }
                }
                else if (dbEx.IsTransient)
                {
                    // Transient DbException without a deterministic SQLSTATE (e.g., Npgsql connection drop/timeout)
                    sawTransportOrTransient = true;
                }
            }

            if (current is TimeoutException or IOException or SocketException or OperationCanceledException)
            {
                sawTransportOrTransient = true;
            }
        }

        return sawTransportOrTransient;
    }

    private async Task PreValidateAllPublicUploadsAsync(
        SubmitPublicApplicationCommand request,
        CancellationToken cancellationToken)
    {
        if (fileRegistryService == null)
            return;

        if (fileRegistryOptions?.Value.EnforceRegistry != true)
        {
            var hasFiles = (request.Documents?.Count ?? 0) > 0 ||
                           (request.ItemBids?.Any(ib => ib.BrochureFileId.HasValue) ?? false);
            if (hasFiles)
            {
                throw new FluentValidation.ValidationException(
                    "Public document promotion is disabled until WP-0.3B migration and WP-0.3C backfill activate StoredFileMetadata enforcement.");
            }
            return;
        }

        if (fileAccessPolicyService == null)
            return;

        if (request.Documents != null)
        {
            foreach (var doc in request.Documents)
            {
                var decision = await fileAccessPolicyService.AuthorizeAsync(
                    doc.FileId,
                    FileAccessOperation.Promote,
                    new FileAccessContext(
                        ActiveTenantId: null,
                        ActorSub: null,
                        IsAuthenticated: false,
                        IsPublicPortalRequest: true,
                        ExpectedProjectId: request.ProjectId,
                        PublicUploadToken: doc.UploadToken),
                    cancellationToken);

                if (!decision.Allowed)
                    throw new FluentValidation.ValidationException(decision.Reason);
            }
        }

        if (request.ItemBids != null)
        {
            foreach (var itemBid in request.ItemBids.Where(ib => ib.BrochureFileId.HasValue))
            {
                var decision = await fileAccessPolicyService.AuthorizeAsync(
                    itemBid.BrochureFileId!.Value,
                    FileAccessOperation.Promote,
                    new FileAccessContext(
                        ActiveTenantId: null,
                        ActorSub: null,
                        IsAuthenticated: false,
                        IsPublicPortalRequest: true,
                        ExpectedProjectId: request.ProjectId,
                        PublicUploadToken: itemBid.BrochureUploadToken),
                    cancellationToken);

                if (!decision.Allowed)
                    throw new FluentValidation.ValidationException(decision.Reason);
            }
        }
    }

    private async Task<(string Url, string OriginalFileName)> StagePublicDocumentAsync(
        Guid fileId,
        string? uploadToken,
        Guid projectId,
        FileAccessScope scope,
        FileConfidentialityLevel confidentiality,
        string ownerResourceType,
        Guid ownerResourceId,
        List<StagedFilePromotion> stagedPromotions,
        CancellationToken cancellationToken)
    {
        if (fileRegistryService != null)
        {
            if (fileRegistryOptions?.Value.EnforceRegistry != true)
            {
                throw new FluentValidation.ValidationException(
                    "Public document promotion is disabled until WP-0.3B migration and WP-0.3C backfill activate StoredFileMetadata enforcement.");
            }

            try
            {
                var staged = await fileRegistryService.ClaimAndStagePublicFileAsync(
                    fileId,
                    uploadToken,
                    projectId,
                    scope,
                    confidentiality,
                    ownerResourceType,
                    ownerResourceId,
                    cancellationToken);
                stagedPromotions.Add(staged);
                return (staged.Url, staged.OriginalFileName);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new FluentValidation.ValidationException(ex.Message);
            }
        }

        return await fileStorageService.PromoteFileAsync(fileId, cancellationToken);
    }
}

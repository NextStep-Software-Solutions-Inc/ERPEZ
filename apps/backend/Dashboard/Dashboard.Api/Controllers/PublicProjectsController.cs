using ERPEZ.Api.Extensions;
using ERPEZ.Application.Features.Procurement.SupplierPortal.Commands.SubmitPublicApplication;
using ERPEZ.Application.Features.Procurement.SupplierPortal.Commands.ValidatePublicApplication;
using ERPEZ.Application.Features.Procurement.SupplierPortal.Dtos;
using ERPEZ.Application.Features.Procurement.SupplierPortal.Queries.GetBidNoticeDownloadUrl;
using ERPEZ.Application.Features.Procurement.SupplierPortal.Queries.GetPublicApplicationStatus;
using ERPEZ.Application.Features.Procurement.SupplierPortal.Queries.GetPublicProjectDetail;
using ERPEZ.Application.Features.Procurement.SupplierPortal.Queries.GetPublicProjects;
using ERPEZ.Application.Features.Procurement.SupplierPortal.Queries.GetPublicProjectStats;
using ERPEZ.Shared.Common;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using ERPEZ.Application.Interfaces;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Application.Features.Procurement.RequestForQuotation.Commands.GenerateRFQDocument;
using ERPEZ.Application.Features.Procurement.RequestForQuotation.Dtos;
using ERPEZ.Domain.Enums;
using ERPEZ.Domain.Interfaces;
using System.IO;
using System.Linq;
using System.Collections.Generic;

namespace ERPEZ.Api.Controllers;

/// <summary>
/// Public-facing controller for BAC Procurement Opportunities, Project Details, Bid Notices, and Supplier Applications.
/// </summary>
[Route("api/public")]
[ApiController]
[AllowAnonymous]
public class PublicProjectsController(ISender mediator) : ControllerBase
{
    /// <summary>
    /// Get aggregated metrics for public procurement opportunities (Active, Public Bidding, SVP, Closing Soon, Closed).
    /// </summary>
    [HttpGet("projects/stats")]
    [ProducesResponseType(typeof(ApiResponse<PublicProjectStatsDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetProjectStats()
    {
        var result = await mediator.Send(new GetPublicProjectStatsQuery());
        return Ok(result);
    }

    /// <summary>
    /// Get paginated list of public procurement projects.
    /// </summary>
    [HttpGet("projects")]
    [ProducesResponseType(typeof(PaginatedApiResponse<PublicProjectListItemDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetProjects([FromQuery] GetPublicProjectsQuery query)
    {
        var result = await mediator.Send(query);
        return Ok(result);
    }

    /// <summary>
    /// Get detailed information for a single public project including document checklists and bid notices.
    /// </summary>
    [HttpGet("projects/{id:guid}")]
    [ProducesResponseType(typeof(ApiResponse<PublicProjectDetailDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetProjectById(Guid id)
    {
        var result = await mediator.Send(new GetPublicProjectDetailQuery(id));
        return result.Succeeded ? Ok(result) : NotFound(result);
    }

    /// <summary>
    /// Download a project bid notice template file.
    /// Streams the actual document file with preserved filename and appropriate content-type.
    /// </summary>
    [HttpGet("projects/{id:guid}/bid-notices/{checklistItemId:guid}/download")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> DownloadBidNotice(
        Guid id,
        Guid checklistItemId,
        [FromServices] IFileStorageService fileStorageService,
        [FromServices] ERPEZ.Application.Interfaces.Services.IFileAccessPolicyService fileAccessPolicyService,
        [FromServices] Microsoft.Extensions.Options.IOptions<ERPEZ.Application.Options.FileRegistryOptions> fileRegistryOptions,
        [FromServices] ERPEZ.Application.Interfaces.Services.IStoragePrivacyGuard? storagePrivacyGuard = null,
        CancellationToken cancellationToken = default)
    {
        var result = await mediator.Send(new GetBidNoticeDownloadUrlQuery(id, checklistItemId), cancellationToken);
        if (!result.Succeeded || string.IsNullOrWhiteSpace(result.Data))
            return NotFound(ApiResponse<object>.Fail("Bid notice template not found."));

        var fileUrl = result.Data;

        // Try extracting Guid fileId from /files/download/{fileId} or raw Guid string
        Guid fileId = Guid.Empty;
        var segments = fileUrl.TrimEnd('/').Split('/');
        var lastSegment = segments.Last();
        if (!Guid.TryParse(lastSegment, out fileId))
        {
            foreach (var segment in segments)
            {
                if (Guid.TryParse(segment, out fileId))
                    break;
            }
        }

        if (fileId != Guid.Empty)
        {
            if (!fileRegistryOptions.Value.EnforceRegistry)
            {
                return StatusCode(
                    StatusCodes.Status503ServiceUnavailable,
                    ApiResponse<object>.Fail("Bid notice file downloads are disabled until WP-0.3B/WP-0.3C file registry activation completes."));
            }

            if (storagePrivacyGuard != null && !await storagePrivacyGuard.EnsureContainersPrivateAsync(cancellationToken))
            {
                return StatusCode(
                    StatusCodes.Status503ServiceUnavailable,
                    ApiResponse<object>.Fail("Storage container privacy verification failed. File downloads are temporarily blocked."));
            }

            var decision = await fileAccessPolicyService.AuthorizeAsync(
                fileId,
                ERPEZ.Application.Interfaces.Services.FileAccessOperation.Download,
                new ERPEZ.Application.Interfaces.Services.FileAccessContext(
                    ActiveTenantId: null,
                    ActorSub: null,
                    IsAuthenticated: false,
                    IsPublicPortalRequest: true,
                    ExpectedProjectId: id),
                cancellationToken);

            if (!decision.Allowed || decision.Metadata == null)
                return StatusCode(decision.HttpStatusCode, ApiResponse<object>.Fail(decision.Reason));

            var stream = await fileStorageService.GetBlobByPathAsync(
                decision.Metadata.ContainerName,
                decision.Metadata.BlobPath,
                cancellationToken);
            if (stream != null)
            {
                var displayName = ERPEZ.Infrastructure.Services.AzureBlobStorageService.SanitizeFileName(decision.Metadata.OriginalFileName);
                var contentType = string.IsNullOrWhiteSpace(decision.Metadata.ContentType)
                    ? GetContentType(displayName)
                    : decision.Metadata.ContentType;
                Response.Headers["X-Content-Type-Options"] = "nosniff";
                Response.Headers["Content-Disposition"] = $"inline; filename=\"{displayName}\"";
                return File(stream, contentType, displayName);
            }
        }

        // WP-0.3A.1 H5: Never perform unvalidated open redirects.
        // External URLs are permitted ONLY over HTTPS to an explicitly allowlisted host.
        if (Uri.TryCreate(fileUrl, UriKind.Absolute, out var uriResult))
        {
            var allowlist = fileRegistryOptions.Value.AllowedExternalRedirectHosts ?? [];
            if (string.Equals(uriResult.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
                allowlist.Any(h => string.Equals(h, uriResult.Host, StringComparison.OrdinalIgnoreCase)))
            {
                return Redirect(uriResult.AbsoluteUri);
            }

            return BadRequest(ApiResponse<object>.Fail("External document redirect is blocked: URL scheme or host is not on the approved allowlist."));
        }

        return NotFound(ApiResponse<object>.Fail("File could not be retrieved from storage."));
    }

    /// <summary>
    /// Download official RFQ document (PDF) for an approved RFQ opportunity on the public portal.
    /// </summary>
    [HttpGet("projects/{id:guid}/rfq-document")]
    [EnableRateLimiting(PublicRateLimitPolicies.publicRfqPdf)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> DownloadPublicRfqDocument(
        Guid id,
        [FromServices] IUnitOfWork unitOfWork,
        [FromServices] IDocumentStorageService storageService,
        CancellationToken cancellationToken)
    {
        var rfq = await unitOfWork.RFQRepository.GetByIdAsync(id, cancellationToken);
        if (rfq == null || rfq.Status != StatusEnum.Approved)
        {
            return NotFound(ApiResponse<object>.Fail("Approved RFQ not found."));
        }

        // Check if a public blank RFQ document was already generated (excluding supplier-specific documents)
        var existingDoc = await unitOfWork.GeneratedDocumentRepository.FindAsync(
            d => d.SourceDocumentId == id 
                && d.DocumentType == DocumentType.Rfq 
                && !d.IsDeleted 
                && !d.FileName.Contains("_Supplier_"),
            cancellationToken);

        Guid documentId;
        if (existingDoc != null)
        {
            documentId = existingDoc.Id;
        }
        else
        {
            var genResult = await mediator.Send(new GenerateRFQDocumentCommand
            {
                RFQId = id,
                Format = ExportFormat.Pdf,
                BlankTemplate = true,
                GeneratedBy = "PublicPortal"
            }, cancellationToken);

            if (!genResult.Succeeded)
            {
                return NotFound(ApiResponse<object>.Fail(genResult.Message ?? "Failed to generate RFQ document."));
            }
            documentId = genResult.Data;
        }

        var doc = await unitOfWork.GeneratedDocumentRepository.FindAsync(d => d.Id == documentId, cancellationToken);
        if (doc == null)
            return NotFound(ApiResponse<object>.Fail("Document record not found."));

        var bytes = await storageService.GetAsync(doc.StoragePath, cancellationToken);
        var fileName = doc.FileName ?? $"RFQ_{rfq.RFQNumber}.pdf";
        if (Response?.Headers != null)
        {
            Response.Headers["X-Content-Type-Options"] = "nosniff";
            Response.Headers["Cache-Control"] = "public, max-age=300";
            Response.Headers["Content-Disposition"] = $"inline; filename=\"{fileName}\"";
        }
        return File(bytes, "application/pdf", fileName);
    }

    private static string GetContentType(string fileName)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        return extension switch
        {
            ".pdf" => "application/pdf",
            ".doc" => "application/msword",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".xls" => "application/vnd.ms-excel",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".ppt" => "application/vnd.ms-powerpoint",
            ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
            ".txt" => "text/plain",
            ".jpg" => "image/jpeg",
            ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".zip" => "application/zip",
            _ => "application/octet-stream"
        };
    }

    /// <summary>
    /// Pre-flight validation for public supplier application prior to file uploading.
    /// Prevents storage exhaustion if the project is closed, deadline passed, duplicate TIN, or over ABC.
    /// </summary>
    [HttpPost("projects/{id:guid}/validate-application")]
    [EnableRateLimiting(PublicRateLimitPolicies.publicValidate)]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ValidateApplication(Guid id, [FromBody] ValidatePublicApplicationRequest request)
    {
        var command = new ValidatePublicApplicationCommand(
            id,
            request.CompanyName,
            request.ContactPerson,
            request.EmailAddress,
            request.ContactNumber,
            request.TinNumber,
            request.BusinessAddress,
            request.ChecklistItemIds,
            request.ProposedBidAmount,
            request.DeliveryPeriod,
            request.PaymentTerms,
            request.WarrantyTerms,
            request.ValidityPeriodDays,
            request.Remarks,
            request.BidSecurityType,
            request.BidSecurityAmount,
            request.BidSecurityNumber,
            request.BidSecurityValidityDays,
            request.ItemBids,
            request.BiddingRoundId
        );

        var result = await mediator.Send(command);
        return result.Succeeded ? Ok(result) : BadRequest(result);
    }

    /// <summary>
    /// Generate a pre-filled RFQ quotation document (PDF) populated with the public applicant's current quotation data.
    /// This allows the supplier to preview or download the filled RFQ, apply signature/stamp, and attach it to their application.
    /// </summary>
    [HttpPost("projects/{id:guid}/generate-quotation")]
    [EnableRateLimiting(PublicRateLimitPolicies.publicQuotation)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> GeneratePublicQuotation(
        Guid id,
        [FromBody] ValidatePublicApplicationRequest request,
        [FromServices] IUnitOfWork unitOfWork,
        [FromServices] IRFQDocumentContextService rfqContextService,
        [FromServices] IDocumentRendererService rendererService,
        CancellationToken cancellationToken)
    {
        var rfq = await unitOfWork.RFQRepository.GetRFQWithDetailsAsync(id, cancellationToken);
        if (rfq == null)
        {
            var project = await unitOfWork.ProcurementProjectRepository.GetWithPublicDetailsByIdAsync(id, cancellationToken);
            if (project != null)
            {
                string[] allowedFallbackStatuses = ["Open", "ClosingSoon", "Published", "ROUTED_TO_PORTAL", "Active", "Posted"];
                var activeRound = project.BiddingRounds.FirstOrDefault(r => !r.IsDeleted && r.Status == BiddingRoundStatus.Active);
                var roundBiddingDoc = activeRound != null
                    ? project.BiddingDocuments.FirstOrDefault(d => !d.IsDeleted && d.BiddingRoundId == activeRound.Id)
                    : project.BiddingDocuments.FirstOrDefault(d => !d.IsDeleted);
                var isProjectPublic = roundBiddingDoc is not null
                    ? roundBiddingDoc.Status == "Posted"
                    : allowedFallbackStatuses.Contains(project.Status);

                if (isProjectPublic && project.ConsolidatedPRId != null)
                {
                    rfq = await unitOfWork.RFQRepository.FindAsync(
                        r => r.ConsolidatedPRId == project.ConsolidatedPRId && !r.IsDeleted,
                        cancellationToken);
                    if (rfq != null)
                    {
                        rfq = await unitOfWork.RFQRepository.GetRFQWithDetailsAsync(rfq.Id, cancellationToken);
                    }
                }
            }
        }

        // WP-0.5 H-3: Require Approved RFQ status (and public project visibility if resolved via project)
        // to prevent anonymous extraction of Draft/Internal RFQ line items, ABC, and PR details.
        if (rfq == null || rfq.IsDeleted || rfq.Status != StatusEnum.Approved)
        {
            return NotFound(ApiResponse<object>.Fail("Approved RFQ opportunity not found."));
        }

        Guid officeId = Guid.Empty;
        var prOfficeId = rfq.RFQItems?
            .Select(i => i.CPRItem?.PurchaseRequest?.OfficeId ?? i.CPRItem?.PRItem?.PurchaseRequest?.OfficeId)
            .FirstOrDefault(oid => oid.HasValue && oid.Value != Guid.Empty);
        if (prOfficeId.HasValue) officeId = prOfficeId.Value;
        if (officeId == Guid.Empty)
        {
            var defaultOffice = await unitOfWork.OfficeRepository.FindAsync(o => !o.IsDeleted, cancellationToken)
                ?? await unitOfWork.OfficeRepository.FindAsync(o => true, cancellationToken);
            if (defaultOffice != null) officeId = defaultOffice.Id;
        }

        var ctx = await rfqContextService.ResolveAsync(rfq.RFQNumber, rfq.Id, officeId, cancellationToken);

        var projectName = !string.IsNullOrWhiteSpace(rfq.Description)
            ? rfq.Description.Trim()
            : (!string.IsNullOrWhiteSpace(rfq.Purpose) ? rfq.Purpose.Trim() : "[Project Name / Purpose]");

        var modeName = !string.IsNullOrWhiteSpace(rfq.ModeOfProcurement?.Name)
            ? rfq.ModeOfProcurement.Name.Trim()
            : "[Mode of Procurement]";

        var dateFormatted = rfq.Date != default
            ? rfq.Date.ToString("MMMM dd, yyyy")
            : DateTime.UtcNow.ToString("MMMM dd, yyyy");

        var deadlineFormatted = rfq.Deadline.HasValue
            ? rfq.Deadline.Value.ToString("dddd, MMMM dd, yyyy 'at 12:00 noon'")
            : "[Deadline Date]";

        var prNumber = !string.IsNullOrWhiteSpace(rfq.ConsolidatedPR?.CPRNumber)
            ? rfq.ConsolidatedPR.CPRNumber.Trim()
            : (!string.IsNullOrWhiteSpace(rfq.TracingNumber) ? rfq.TracingNumber.Trim() : "[PR / Tracing No.]");

        var itemBidsDict = request.ItemBids?.ToDictionary(b => b.RFQItemId) ?? new Dictionary<Guid, PublicItemBidDto>();

        var rawRfqItems = (rfq.RFQItems ?? []).Where(i => !i.IsDeleted).ToList();
        var rfqItems = rawRfqItems.Select((item, idx) =>
        {
            itemBidsDict.TryGetValue(item.Id, out var bid);
            var quotedUnit = bid != null && bid.UnitPrice > 0 ? (decimal?)bid.UnitPrice : null;
            var quotedTotal = quotedUnit.HasValue ? (decimal?)(quotedUnit.Value * item.Quantity) : null;
            var brand = bid?.Brand?.Trim();
            var model = bid?.Model?.Trim();
            var offeredSpecs = !string.IsNullOrWhiteSpace(brand)
                ? string.Join(" ", new[] { brand, model, bid?.Color?.Trim() }.Where(s => !string.IsNullOrWhiteSpace(s)))
                : null;

            return new RfqItemDataDto
            {
                ItemNo = idx + 1,
                ItemName = item.ItemNameSnapshot?.Trim() ?? string.Empty,
                Specifications = item.CPRItem?.PRItem?.Description?.Trim() ?? item.ItemNameSnapshot?.Trim() ?? string.Empty,
                Quantity = item.Quantity,
                Unit = item.CPRItem?.PRItem?.PPMPItem?.Unit?.Trim() ?? "lot",
                ApprovedUnitCost = item.UnitPriceSnapshot,
                ApprovedTotalCost = item.Quantity * item.UnitPriceSnapshot,
                QuotedUnitPrice = quotedUnit,
                QuotedTotalCost = quotedTotal,
                OfferedBrand = brand,
                OfferedModel = model,
                OfferedSpecifications = offeredSpecs
            };
        }).ToList();

        var supplier = new RfqSupplierDataDto
        {
            SupplierName = !string.IsNullOrWhiteSpace(request.CompanyName) ? request.CompanyName.Trim() : "[Supplier / Bidder Name]",
            TradeName = !string.IsNullOrWhiteSpace(request.CompanyName) ? request.CompanyName.Trim() : "[Business / Store Name]",
            Address = request.BusinessAddress?.Trim() ?? string.Empty,
            ContactPerson = request.ContactPerson?.Trim() ?? string.Empty,
            ContactNumber = request.ContactNumber?.Trim() ?? string.Empty,
            Email = request.EmailAddress?.Trim() ?? string.Empty,
            TINNumber = request.TinNumber?.Trim() ?? string.Empty,
            PhilGEPSNumber = string.Empty,
            QuotedItems = rfqItems
        };

        var deliveryPeriod = !string.IsNullOrWhiteSpace(request.DeliveryPeriod)
            ? request.DeliveryPeriod.Trim()
            : (!string.IsNullOrWhiteSpace(rfq.DeliveryPeriod) ? rfq.DeliveryPeriod.Trim() : "[Delivery Period]");

        var rfqData = new RfqDataDto
        {
            RFQId = rfq.Id,
            RFQNumber = rfq.RFQNumber,
            QuotationNo = rfq.RFQNumber,
            ProjectName = projectName,
            Date = dateFormatted,
            Deadline = deadlineFormatted,
            ModeOfProcurement = modeName,
            ApprovedBudgetForContract = rfqItems.Sum(i => i.ApprovedTotalCost),
            PRNumber = prNumber,
            BacResolutionNumber = string.Empty,
            ProcuringEntity = ctx.ProcuringEntity,
            ProcuringEntityAddress = ctx.ProcuringEntityAddress,
            SubmissionLocation = ctx.SubmissionLocation,
            DeliveryLocation = ctx.DeliveryLocation,
            ContactEmail = ctx.ContactEmail,
            ContactPhone = ctx.ContactPhone,
            BacChairpersonName = ctx.BacChairpersonName,
            BacChairpersonTitle = ctx.BacChairpersonTitle,
            BacSecName = ctx.BacSecName,
            DeliveryPeriod = deliveryPeriod,
            IsBlankTemplate = false,
            SignatoryName = !string.IsNullOrWhiteSpace(request.ContactPerson) ? request.ContactPerson.Trim() : null,
            DateSigned = DateTime.UtcNow.ToString("MMMM dd, yyyy"),
            Items = rfqItems,
            Suppliers = new List<RfqSupplierDataDto> { supplier }
        };

        var bytes = await rendererService.RenderAsync(rfqData, DocumentType.Rfq, ExportFormat.Pdf, cancellationToken);
        var safeCompanyName = string.Concat((request.CompanyName ?? "Supplier").Split(Path.GetInvalidFileNameChars()));
        var fileName = $"RFQ_{rfq.RFQNumber}_Quotation_{safeCompanyName}.pdf";
        if (Response?.Headers != null)
        {
            Response.Headers["Cache-Control"] = "private, no-store, no-cache";
            Response.Headers["Pragma"] = "no-cache";
            Response.Headers["X-Content-Type-Options"] = "nosniff";
            Response.Headers["Content-Disposition"] = $"inline; filename=\"{fileName}\"";
        }
        return File(bytes, "application/pdf", fileName);
    }

    /// <summary>
    /// Submit a public supplier application with required documents for a procurement project.
    /// </summary>
    [HttpPost("projects/{id:guid}/apply")]
    [EnableRateLimiting(PublicRateLimitPolicies.publicApply)]
    [ProducesResponseType(typeof(ApiResponse<Guid>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> SubmitApplication(Guid id, [FromBody] SubmitPublicApplicationRequest request)
    {
        var command = new SubmitPublicApplicationCommand(
            id,
            request.CompanyName,
            request.ContactPerson,
            request.EmailAddress,
            request.ContactNumber,
            request.TinNumber,
            request.BusinessAddress,
            request.Documents.Select(d => new ApplicationDocumentUploadItem(d.ChecklistItemId, d.FileId, d.UploadToken)).ToList(),
            request.ProposedBidAmount,
            request.DeliveryPeriod,
            request.PaymentTerms,
            request.WarrantyTerms,
            request.ValidityPeriodDays,
            request.Remarks,
            request.BidSecurityType,
            request.BidSecurityAmount,
            request.BidSecurityNumber,
            request.BidSecurityValidityDays,
            request.ItemBids,
            request.BiddingRoundId
        );

        var result = await mediator.Send(command);
        return result.Succeeded ? Ok(result) : BadRequest(result);
    }

    /// <summary>
    /// Check application submission and review status (WP-0.5 M-2: requires applicant TIN ownership proof and masks PII).
    /// </summary>
    [HttpGet("applications/{id:guid}/status")]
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

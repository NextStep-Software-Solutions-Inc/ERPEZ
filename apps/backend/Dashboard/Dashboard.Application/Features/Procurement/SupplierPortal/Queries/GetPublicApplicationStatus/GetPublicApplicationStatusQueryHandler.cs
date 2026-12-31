using System.Security.Cryptography;
using System.Text;
using ERPEZ.Application.Features.Procurement.SupplierPortal.Dtos;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using MediatR;

namespace ERPEZ.Application.Features.Procurement.SupplierPortal.Queries.GetPublicApplicationStatus;

/// <summary>
/// WP-0.5 M-2: Requires applicant TIN ownership verification (returning uniform NotFound on missing/mismatched TIN)
/// and masks supplier contact PII (ContactPerson, EmailAddress) in anonymous status responses.
/// </summary>
public class GetPublicApplicationStatusQueryHandler(IUnitOfWork unitOfWork)
    : IRequestHandler<GetPublicApplicationStatusQuery, ApiResponse<PublicApplicationStatusDto>>
{
    public async Task<ApiResponse<PublicApplicationStatusDto>> Handle(
        GetPublicApplicationStatusQuery request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.VerificationTin))
        {
            throw new NotFoundException("Application not found.");
        }

        var application = await unitOfWork.PublicSupplierApplicationRepository
            .GetWithDocumentsByIdAsync(request.Id, cancellationToken)
            ?? throw new NotFoundException("Application not found.");

        if (!VerifyNormalizedTin(request.VerificationTin, application.TinNumber))
        {
            throw new NotFoundException("Application not found.");
        }

        var dto = new PublicApplicationStatusDto
        {
            Id                   = application.Id,
            ProcurementProjectId = application.ProcurementProjectId,
            BiddingRoundId       = application.BiddingRoundId,
            RoundNumber          = application.BiddingRound?.RoundNumber,
            ProjectTitle         = application.ProcurementProject?.Title ?? string.Empty,
            CompanyName          = application.CompanyName,
            ContactPerson        = MaskPersonName(application.ContactPerson),
            EmailAddress         = MaskEmail(application.EmailAddress),
            Status               = application.Status,
            SubmittedAt          = application.SubmittedAt,
            Documents = application.UploadedDocuments.Select(d => new SubmittedDocumentDto
            {
                ChecklistItemId  = d.ChecklistItemId,
                DocumentName     = d.ChecklistItem?.MasterDocumentType?.Name
                                 ?? d.ChecklistItem?.CustomDocumentName
                                 ?? string.Empty,
                OriginalFileName = d.OriginalFileName,
                UploadedAt       = d.UploadedAt
            }).ToList()
        };

        return ApiResponse<PublicApplicationStatusDto>.Success(dto);
    }

    private static string NormalizeTin(string? tin)
    {
        if (string.IsNullOrWhiteSpace(tin)) return string.Empty;
        var sb = new StringBuilder(tin.Length);
        foreach (var ch in tin)
        {
            if (char.IsLetterOrDigit(ch))
                sb.Append(char.ToUpperInvariant(ch));
        }
        return sb.ToString();
    }

    private static bool VerifyNormalizedTin(string? provided, string? expected)
    {
        var a = Encoding.UTF8.GetBytes(NormalizeTin(provided));
        var b = Encoding.UTF8.GetBytes(NormalizeTin(expected));
        return a.Length > 0 && a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    internal static string MaskPersonName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        var parts = name.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', parts.Select(p => p.Length <= 1 ? "*" : $"{p[0]}***"));
    }

    internal static string MaskEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return string.Empty;
        var trimmed = email.Trim();
        var atIndex = trimmed.IndexOf('@');
        if (atIndex <= 0 || atIndex >= trimmed.Length - 1) return "***";
        var local = trimmed[..atIndex];
        var domain = trimmed[(atIndex + 1)..];
        var dotIndex = domain.LastIndexOf('.');
        var maskedLocal = local.Length <= 1 ? "*" : $"{local[0]}***";
        if (dotIndex <= 0) return $"{maskedLocal}@***";
        return $"{maskedLocal}@{domain[0]}***{domain[dotIndex..]}";
    }
}

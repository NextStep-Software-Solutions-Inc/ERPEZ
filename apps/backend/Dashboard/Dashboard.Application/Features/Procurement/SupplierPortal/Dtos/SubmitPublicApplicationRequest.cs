using ERPEZ.Application.Features.Procurement.SupplierPortal.Commands.SubmitPublicApplication;

namespace ERPEZ.Application.Features.Procurement.SupplierPortal.Dtos;

public record SubmitPublicApplicationRequest(
    string CompanyName,
    string ContactPerson,
    string EmailAddress,
    string ContactNumber,
    string TinNumber,
    string BusinessAddress,
    List<ApplicationDocumentUploadItem> Documents,
    decimal? ProposedBidAmount = null,
    string? DeliveryPeriod = null,
    string? PaymentTerms = null,
    string? WarrantyTerms = null,
    int? ValidityPeriodDays = null,
    string? Remarks = null,
    string? BidSecurityType = null,
    decimal? BidSecurityAmount = null,
    string? BidSecurityNumber = null,
    int? BidSecurityValidityDays = null,
    List<PublicItemBidDto>? ItemBids = null,
    Guid? BiddingRoundId = null);
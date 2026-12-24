using ERPEZ.Domain.Enums;
using ERPEZ.Shared.Constants;

namespace ERPEZ.Application.Common.Helpers;

/// <summary>
/// Maps each generated document type to the permission required to read it.
/// Mirrors the permission that guards the corresponding generate endpoint.
/// Unknown document types return null so callers fail closed.
/// </summary>
public static class GeneratedDocumentPermissions
{
    public static string? GetRequiredPermission(DocumentType documentType) => documentType switch
    {
        DocumentType.Ppmp => Permissions.Procurement.ppmpView,
        DocumentType.App => Permissions.Procurement.appManage,
        DocumentType.Lib => Permissions.Planning.libView,
        DocumentType.BudgetModification => Permissions.Planning.libView,
        DocumentType.LibRealignment => Permissions.Planning.libView,
        DocumentType.Wfp => Permissions.Planning.wfpView,
        DocumentType.Opcr => Permissions.Planning.opcrView,
        DocumentType.OpcrRating => Permissions.Planning.opcrView,
        DocumentType.ConsolidatedOpcr => Permissions.Planning.opcrView,
        DocumentType.MarketScoping => Permissions.Planning.marketScopingView,
        DocumentType.BacResolution => Permissions.Procurement.bacManage,
        DocumentType.PurchaseRequest => Permissions.Procurement.prManage,
        DocumentType.Apr => Permissions.Procurement.prManage,
        DocumentType.NoticeOfAward => Permissions.Procurement.awardView,
        DocumentType.Rfq => Permissions.Procurement.rfqManage,
        DocumentType.Aob => Permissions.Procurement.aobManage,
        DocumentType.DirectContracting => Permissions.Procurement.bacManage,
        DocumentType.Contract => Permissions.Procurement.contractView,
        DocumentType.NoticeToProceed => Permissions.Procurement.ntpView,
        DocumentType.PurchaseOrder => Permissions.Procurement.poManage,
        _ => null
    };
}

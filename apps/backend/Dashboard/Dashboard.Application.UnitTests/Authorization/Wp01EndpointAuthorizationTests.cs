using System.Reflection;
using ERPEZ.Shared.Authorization;
using ERPEZ.Shared.Constants;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Xunit;

namespace Dashboard.Application.UnitTests.Authorization;

/// <summary>
/// WP-0.1: endpoint-level authentication and permission inventory for the Dashboard API.
/// Every action must be explicitly anonymous (allow-listed), permission-protected, or
/// explicitly documented as authenticated-only with an in-action resource check.
/// </summary>
public class Wp01EndpointAuthorizationTests
{
    private static readonly Assembly apiAssembly = typeof(ERPEZ.Api.Controllers.NoticeOfAwardController).Assembly;

    /// <summary>Intentionally public routes. Changing this list requires security review.</summary>
    private static readonly HashSet<string> anonymousAllowList =
    [
        "AgencyController.GetLogo",
        "AuthController.GetDevUsers",
        "AuthController.DevLogin",
        "FilesController.PublicUpload",
        "PublicProjectsController.GetProjectStats",
        "PublicProjectsController.GetProjects",
        "PublicProjectsController.GetProjectById",
        "PublicProjectsController.DownloadBidNotice",
        "PublicProjectsController.DownloadPublicRfqDocument",
        "PublicProjectsController.ValidateApplication",
        "PublicProjectsController.GeneratePublicQuotation",
        "PublicProjectsController.SubmitApplication",
        "PublicProjectsController.GetApplicationStatus",
        "PublicApplicationsController.GetApplicationStatus"
    ];

    /// <summary>
    /// Authenticated routes that intentionally carry no single static permission.
    /// File routes are governed by WP-0.3/WP-0.4; the generated-document download performs
    /// a per-document-type permission check inside the action.
    /// </summary>
    private static readonly HashSet<string> authenticatedOnlyAllowList =
    [
        "AuthController.GetMyPermissions",
        "AgencyController.GetLetterhead",
        // Pre-existing, outside WP-0.1 procurement scope: license status readable by any signed-in user.
        "AmsLicenseController.GetStatus",
        // Pre-existing self-service lookups needed before a user's permissions are known.
        "AmsRolesController.GetMyOperationalRoles",
        "TenantContextController.GetAvailable",
        "TenantContextController.GetContext",
        "FilesController.Upload",
        "FilesController.DeleteTempFile",
        "FilesController.GetDownloadUrl",
        "FilesController.Download",
        "FilesController.Preview",
        "DocumentController.Download"
    ];

    public static TheoryData<string, string> Wp01ExpectedPermissions()
    {
        var data = new TheoryData<string, string>();
        void Add(string controller, string permission, params string[] actions)
        {
            foreach (var action in actions)
            {
                data.Add($"{controller}.{action}", permission);
            }
        }

        // Previously unauthenticated (40 routes)
        Add("BidEvaluationController", Permissions.Procurement.bacManage,
            "SubmitBiddingPackage", "GetBiddingSubmissions", "RecordBidOpening", "GetProjectBidEvaluation",
            "EvaluateProjectBids", "SendPostQualificationNotice", "LogPostQualificationDocsReceived",
            "RecordPostQualificationResult", "CreateBiddingAwardRecommendation");
        Add("NoticeOfAwardController", Permissions.Procurement.awardView,
            "GetNoticeOfAwards", "GetSummary", "GetById", "GetPdf");
        Add("NoticeOfAwardController", Permissions.Procurement.bacManage,
            "GetAvailableResolutions", "Create", "Update", "Submit", "LogMilestone",
            "RecordJustification", "RecordCascadeDecision", "Delete", "GenerateDocument");
        Add("NoticeOfAwardController", Permissions.Procurement.awardApprove, "Approve", "Return");
        Add("NoticeOfAwardController", Permissions.Procurement.poManage, "GetAvailableNoasForPO");
        Add("DirectAcquisitionController", Permissions.Procurement.directAcquisitionView,
            "GetSummary", "GetDirectAcquisitions", "GetDirectAcquisitionById");
        Add("DirectAcquisitionController", Permissions.Procurement.directAcquisitionManage,
            "CreateDirectAcquisition", "RecordPurchaseEntry", "ChangeStatus", "Delete");
        Add("DirectAcquisitionController", Permissions.Procurement.directAcquisitionApprove,
            "Approve", "Return");
        Add("DirectAcquisitionController", Permissions.Procurement.poManage, "GetAvailableDirectAcquisitionsForPO");
        Add("ResolutionClauseController", Permissions.Procurement.bacManage,
            "CreateResolutionClause", "GetResolutionClauses", "GetResolutionClauseById",
            "UpdateResolutionClause", "DeleteResolutionClause");

        // Previously authenticated without permission
        Add("BACProjectController", Permissions.Procurement.bacManage,
            "GenerateSchedule", "RegenerateSchedule", "GetScheduleByResolutionId", "UpdateMilestone",
            "SetMilestoneCompletion", "ConfirmSchedule", "LockSchedule", "GetAllSchedules",
            "GetCalendarEventsSummary", "ReturnProject");
        Add("ContractsController", Permissions.Procurement.contractView,
            "GetContracts", "GetSummary", "GetAvailableNoas", "GetById", "GetPdf");
        Add("ContractsController", Permissions.Procurement.contractManage,
            "Create", "Update", "Submit", "Cancel", "Delete", "GenerateDocument");
        Add("ContractsController", Permissions.Procurement.contractApprove, "Approve", "Return");
        Add("NoticeToProceedController", Permissions.Procurement.ntpView,
            "GetNoticeToProceeds", "GetSummary", "GetAvailableContracts", "GetById", "GetByContractId", "GetPdf");
        Add("NoticeToProceedController", Permissions.Procurement.ntpManage,
            "Create", "Update", "RecordReceipt", "Cancel", "Delete", "GenerateDocument");
        Add("NoticeToProceedController", Permissions.Procurement.ntpIssue, "Issue");
        Add("ProcurementDashboardController", Permissions.Procurement.bacManage,
            "GetSummary", "GetScorecard", "GetBottleneck", "GetAnalytics", "GetAuditTrail",
            "GetDirectContractingReport");
        Add("ProcurementDashboardController", Permissions.Procurement.awardView, "GetNOAReport");
        Add("ProcurementDashboardController", Permissions.Procurement.contractView,
            "GetContractRisk", "GetBudgetBurn", "GetContractReport");
        Add("ProcurementDashboardController", Permissions.Procurement.ntpView, "GetNTPReport");
        Add("ProcurementDashboardController", Permissions.Procurement.poManage, "GetPOReport");
        Add("ProcurementDashboardController", Permissions.Procurement.prManage,
            "GetPRReport", "GetConsolidatedPRReport");
        Add("ProcurementDashboardController", Permissions.Procurement.directAcquisitionView, "GetDirectAcquisitionReport");
        Add("ProcurementDashboardController", Permissions.Procurement.rfqManage, "GetRFQReport");
        Add("ProcurementDashboardController", Permissions.Procurement.supplierView, "GetSupplierPerformance");
        Add("DocumentController", Permissions.Procurement.prManage, "GeneratePurchaseRequest", "GenerateApr");
        Add("DocumentController", Permissions.Procurement.bacManage, "GenerateNoticeOfAward");
        Add("DocumentController", Permissions.Procurement.poManage, "GenerateNoticeToProceed");
        Add("PurchaseRequestController", Permissions.Procurement.prCreate,
            "GetEligiblePPMPsByOffice", "GetEligibleAPRsByOffice");

        return data;
    }

    [Theory]
    [MemberData(nameof(Wp01ExpectedPermissions))]
    public void Wp01Route_ShouldRequireAuthenticationAndExpectedPermission(string actionKey, string expectedPermission)
    {
        var action = FindAction(actionKey);

        action.IsAnonymous.Should().BeFalse($"{actionKey} must not allow anonymous access");
        action.RequiresAuthentication.Should().BeTrue($"{actionKey} must require authentication");
        action.Permissions.Should().BeEquivalentTo([expectedPermission],
            $"{actionKey} must be guarded by exactly the approved WP-0.1 permission");
    }

    [Fact]
    public void EveryAction_ShouldBeAuthenticatedUnlessExplicitlyAllowListedAsPublic()
    {
        var unprotected = GetAllActions()
            .Where(a => !a.RequiresAuthentication && !a.IsAnonymous)
            .Select(a => a.Key)
            .ToList();

        unprotected.Should().BeEmpty("every Dashboard API action must declare [Authorize]/[HasPermission] or [AllowAnonymous]");
    }

    [Fact]
    public void AnonymousActions_ShouldMatchTheApprovedPublicRouteAllowList()
    {
        var anonymous = GetAllActions().Where(a => a.IsAnonymous).Select(a => a.Key).ToHashSet();

        anonymous.Should().BeEquivalentTo(anonymousAllowList,
            "public routes must not be added or removed without security review");
    }

    [Fact]
    public void AuthenticatedActions_ShouldCarryAPermissionUnlessExplicitlyDocumented()
    {
        var missingPermission = GetAllActions()
            .Where(a => !a.IsAnonymous && a.Permissions.Count == 0 && !authenticatedOnlyAllowList.Contains(a.Key))
            .Select(a => a.Key)
            .OrderBy(k => k)
            .ToList();

        missingPermission.Should().BeEmpty(
            "authenticated actions must declare a functional permission; missing: {0}",
            string.Join(", ", missingPermission));
    }

    private static ActionAuthorization FindAction(string actionKey)
    {
        var matches = GetAllActions().Where(a => a.Key == actionKey).ToList();
        matches.Should().NotBeEmpty($"action {actionKey} must exist in the Dashboard API");
        return matches[0];
    }

    private static IEnumerable<ActionAuthorization> GetAllActions()
    {
        var controllers = apiAssembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract && t.IsPublic);

        foreach (var controller in controllers)
        {
            var classAnonymous = controller.GetCustomAttributes<AllowAnonymousAttribute>(true).Any();
            var classAuthorize = controller.GetCustomAttributes<AuthorizeAttribute>(true).Any();
            var classPermissions = controller.GetCustomAttributes<HasPermissionAttribute>(true).Select(p => p.Permission);

            var actions = controller.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
                .Where(m => m.GetCustomAttributes<HttpMethodAttribute>(true).Any());

            foreach (var method in actions)
            {
                var methodPermissions = method.GetCustomAttributes<HasPermissionAttribute>(true).Select(p => p.Permission);
                yield return new ActionAuthorization(
                    $"{controller.Name}.{method.Name}",
                    classAnonymous || method.GetCustomAttributes<AllowAnonymousAttribute>(true).Any(),
                    classAuthorize || method.GetCustomAttributes<AuthorizeAttribute>(true).Any(),
                    classPermissions.Concat(methodPermissions).Distinct().ToList());
            }
        }
    }

    private sealed record ActionAuthorization(string Key, bool IsAnonymous, bool RequiresAuthentication, IReadOnlyList<string> Permissions);
}

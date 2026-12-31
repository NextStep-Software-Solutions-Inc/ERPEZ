using System.Reflection;
using System.Security.Claims;
using System.Text;
using ERPEZ.Api;
using ERPEZ.Api.Controllers;
using ERPEZ.Api.Extensions;
using ERPEZ.Application.Features.Procurement.RequestForQuotation.Dtos;
using ERPEZ.Application.Features.Procurement.SupplierPortal.Dtos;
using ERPEZ.Application.Features.Procurement.SupplierPortal.Queries.GetPublicApplicationStatus;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Domain.Entities.Planning;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Enums;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Infrastructure.Persistence;
using ERPEZ.Shared.Exceptions;
using ERPEZ.Shared.Interfaces;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using Sieve.Services;
using Xunit;

namespace Dashboard.Application.UnitTests.Authorization;

/// <summary>
/// WP-0.5 Public Route Security Audit Remediation Tests (Dashboard.Api):
/// - H-1: HangfireDashboardAuthorizationFilter requires authenticated Platform Administrator.
/// - H-3: GeneratePublicQuotation rejects Draft/Unapproved RFQs (404) and emits no-store/nosniff headers for Approved RFQs.
/// - M-1: Global AuthorizationOptions.FallbackPolicy requires authenticated users.
/// - M-2: GetPublicApplicationStatus requires TIN ownership verification and masks ContactPerson/EmailAddress PII.
/// - M-3: Public endpoints carry explicit [EnableRateLimiting] policies.
/// - M-4: AgencyController.GetLogo fails closed (404) on unresolved/empty tenant context.
/// - L-1: DownloadPublicRfqDocument emits nosniff/cache headers and rejects Draft RFQs.
/// </summary>
public class Wp05PublicRouteSecurityTests
{
    private readonly Guid tenantId = ApplicationDbContext.DefaultTestTenantId;

    private static ApplicationDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static UnitOfWork CreateUow(ApplicationDbContext db)
    {
        var sp = new Mock<IServiceProvider>();
        sp.Setup(s => s.GetService(typeof(ISieveProcessor))).Returns(Mock.Of<ISieveProcessor>());
        return new UnitOfWork(db, sp.Object);
    }

    // ── H-1: Hangfire Dashboard Authorization ────────────────────────────────

    [Fact]
    public void H1_HangfireAuthorizationFilter_DeniesAnonymousAndOrdinaryUsers_AllowsPlatformAdmin()
    {
        HangfireDashboardAuthorizationFilter.IsAuthorizedPlatformAdmin(null).Should().BeFalse();
        HangfireDashboardAuthorizationFilter.IsAuthorizedPlatformAdmin(new ClaimsPrincipal(new ClaimsIdentity())).Should().BeFalse();

        var ordinaryUser = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "user-1"), new Claim(ClaimTypes.Role, "System Administrator")],
            authenticationType: "TestAuth"));
        HangfireDashboardAuthorizationFilter.IsAuthorizedPlatformAdmin(ordinaryUser).Should().BeFalse();

        var superAdminByClaim = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "admin-1"), new Claim("is_super_admin", "true")],
            authenticationType: "TestAuth"));
        HangfireDashboardAuthorizationFilter.IsAuthorizedPlatformAdmin(superAdminByClaim).Should().BeTrue();

        var platformAdminByRole = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "admin-2"), new Claim(ClaimTypes.Role, "Platform Administrator")],
            authenticationType: "TestAuth"));
        HangfireDashboardAuthorizationFilter.IsAuthorizedPlatformAdmin(platformAdminByRole).Should().BeTrue();
    }

    // ── H-3: Public Quotation Generation Approval Gate ───────────────────────

    [Theory]
    [InlineData(StatusEnum.Draft)]
    [InlineData(StatusEnum.Submitted)]
    [InlineData(StatusEnum.Returned)]
    public async Task H3_GeneratePublicQuotation_DraftOrUnapprovedRfq_Returns404WithoutRendering(StatusEnum rfqStatus)
    {
        using var db = CreateDb();
        var rfqId = Guid.NewGuid();
        db.RFQs!.Add(new RFQ
        {
            Id = rfqId,
            TenantId = tenantId,
            RFQNumber = "RFQ-DRAFT-001",
            Description = "Internal Draft RFQ",
            Status = rfqStatus,
            TotalAmount = 50_000m
        });
        await db.SaveChangesAsync();

        var rendererMock = new Mock<IDocumentRendererService>();
        var ctxServiceMock = new Mock<IRFQDocumentContextService>();
        var controller = new PublicProjectsController(Mock.Of<ISender>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var result = await controller.GeneratePublicQuotation(
            rfqId,
            new ValidatePublicApplicationRequest("Acme Corp", "Jane", "jane@acme.test", "09170000001", "123-456-789", "Manila", []),
            CreateUow(db),
            ctxServiceMock.Object,
            rendererMock.Object,
            CancellationToken.None);

        result.Should().BeOfType<NotFoundObjectResult>();
        rendererMock.Verify(r => r.RenderAsync(It.IsAny<RfqDataDto>(), It.IsAny<DocumentType>(), It.IsAny<ExportFormat>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task H3_GeneratePublicQuotation_ApprovedRfq_ReturnsPdfWithNoStoreAndNoSniffHeaders()
    {
        using var db = CreateDb();
        var rfqId = Guid.NewGuid();
        db.RFQs!.Add(new RFQ
        {
            Id = rfqId,
            TenantId = tenantId,
            RFQNumber = "RFQ-APPROVED-001",
            Description = "Approved Public RFQ",
            Status = StatusEnum.Approved,
            TotalAmount = 50_000m,
            RFQItems =
            [
                new RFQItem { Id = Guid.NewGuid(), TenantId = tenantId, RFQId = rfqId, ItemNameSnapshot = "Paper", Quantity = 10, UnitPriceSnapshot = 200m }
            ]
        });
        await db.SaveChangesAsync();

        var ctxServiceMock = new Mock<IRFQDocumentContextService>();
        ctxServiceMock.Setup(s => s.ResolveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RFQDocumentContext
            {
                ProcuringEntity = "Test Agency",
                ProcuringEntityAddress = "Manila",
                BacChairpersonName = "Chair",
                BacChairpersonTitle = "BAC Chairperson",
                BacSecName = "Sec",
                SubmissionLocation = "BAC Office",
                DeliveryLocation = "Supply Office",
                ContactEmail = "bac@agency.test",
                ContactPhone = "02-8000-0000"
            });
        var rendererMock = new Mock<IDocumentRendererService>();
        rendererMock.Setup(r => r.RenderAsync(It.IsAny<RfqDataDto>(), DocumentType.Rfq, ExportFormat.Pdf, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Encoding.UTF8.GetBytes("%PDF-1.4 sample"));

        var controller = new PublicProjectsController(Mock.Of<ISender>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var result = await controller.GeneratePublicQuotation(
            rfqId,
            new ValidatePublicApplicationRequest("Acme Corp", "Jane", "jane@acme.test", "09170000001", "123-456-789", "Manila", []),
            CreateUow(db),
            ctxServiceMock.Object,
            rendererMock.Object,
            CancellationToken.None);

        result.Should().BeOfType<FileContentResult>();
        controller.Response.Headers["Cache-Control"].ToString().Should().Be("private, no-store, no-cache");
        controller.Response.Headers["Pragma"].ToString().Should().Be("no-cache");
        controller.Response.Headers["X-Content-Type-Options"].ToString().Should().Be("nosniff");
    }

    // ── M-1: Global Authorization Fallback Policy ────────────────────────────

    [Fact]
    public void M1_DashboardApi_ConfiguresGlobalAuthenticatedFallbackPolicy()
    {
        var builder = WebApplication.CreateBuilder();
        builder.AddApiServices();
        using var sp = builder.Services.BuildServiceProvider();

        var authOptions = sp.GetRequiredService<IOptions<AuthorizationOptions>>().Value;
        authOptions.FallbackPolicy.Should().NotBeNull();
        authOptions.FallbackPolicy!.Requirements.Should().Contain(r => r is DenyAnonymousAuthorizationRequirement);
    }

    // ── M-2: Application Status Ownership Verification & PII Masking ─────────

    [Fact]
    public async Task M2_GetPublicApplicationStatus_RequiresMatchingTin_AndMasksContactPii()
    {
        using var db = CreateDb();
        var projectId = Guid.NewGuid();
        var roundId = Guid.NewGuid();
        var appId = Guid.NewGuid();

        db.ProcurementProjects!.Add(new ProcurementProject
        {
            Id = projectId,
            TenantId = tenantId,
            Title = "Public Server Procurement",
            Status = "Published",
            ABC = 100_000m
        });
        db.BiddingRounds!.Add(new BiddingRound
        {
            Id = roundId,
            TenantId = tenantId,
            ProcurementProjectId = projectId,
            RoundNumber = 1,
            Status = ERPEZ.Domain.Enums.BiddingRoundStatus.Active,
            SnapshotABC = 100_000m
        });
        db.PublicSupplierApplications!.Add(new PublicSupplierApplication
        {
            Id = appId,
            TenantId = tenantId,
            ProcurementProjectId = projectId,
            BiddingRoundId = roundId,
            CompanyName = "Acme Builders Inc.",
            ContactPerson = "Juan Dela Cruz",
            EmailAddress = "juan.delacruz@acmebuilders.ph",
            ContactNumber = "09171234567",
            TinNumber = "123-456-789-000",
            BusinessAddress = "Manila",
            Status = "Submitted",
            SubmittedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var handler = new GetPublicApplicationStatusQueryHandler(CreateUow(db));

        // 1. Missing TIN -> NotFound
        await Assert.ThrowsAsync<NotFoundException>(() =>
            handler.Handle(new GetPublicApplicationStatusQuery(appId, null), CancellationToken.None));

        // 2. Wrong TIN -> NotFound
        await Assert.ThrowsAsync<NotFoundException>(() =>
            handler.Handle(new GetPublicApplicationStatusQuery(appId, "999-999-999-000"), CancellationToken.None));

        // 3. Matching TIN (normalized without dashes) -> Succeeds with masked PII
        var res = await handler.Handle(new GetPublicApplicationStatusQuery(appId, "123456789000"), CancellationToken.None);
        res.Succeeded.Should().BeTrue();
        res.Data!.CompanyName.Should().Be("Acme Builders Inc.");
        res.Data.ContactPerson.Should().NotContain("Juan");
        res.Data.ContactPerson.Should().Be("J*** D*** C***");
        res.Data.EmailAddress.Should().NotContain("juan.delacruz");
        res.Data.EmailAddress.Should().Be("j***@a***.ph");
    }

    [Fact]
    public async Task M2a_PublicStatusControllers_IgnoreQueryStringTin_AndUseHeaderOnly()
    {
        var appId = Guid.NewGuid();
        GetPublicApplicationStatusQuery? captured = null;
        var mediatorMock = new Mock<ISender>();
        mediatorMock
            .Setup(m => m.Send(It.IsAny<GetPublicApplicationStatusQuery>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<ERPEZ.Shared.Common.ApiResponse<PublicApplicationStatusDto>>, CancellationToken>((q, _) =>
                captured = (GetPublicApplicationStatusQuery)q)
            .ReturnsAsync(ERPEZ.Shared.Common.ApiResponse<PublicApplicationStatusDto>.Success(new PublicApplicationStatusDto { Id = appId }));

        // Verify neither controller action binds a 'tin' query parameter
        typeof(PublicApplicationsController)
            .GetMethod(nameof(PublicApplicationsController.GetApplicationStatus))!
            .GetParameters()
            .Should().NotContain(p => string.Equals(p.Name, "tin", StringComparison.OrdinalIgnoreCase));
        typeof(PublicProjectsController)
            .GetMethod(nameof(PublicProjectsController.GetApplicationStatus))!
            .GetParameters()
            .Should().NotContain(p => string.Equals(p.Name, "tin", StringComparison.OrdinalIgnoreCase));

        // 1. PublicApplicationsController: query-string ?tin=... is ignored when header is absent
        var httpCtxQueryOnly = new DefaultHttpContext();
        httpCtxQueryOnly.Request.QueryString = new QueryString("?tin=123-456-789-000");
        var appController = new PublicApplicationsController(mediatorMock.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = httpCtxQueryOnly }
        };
        await appController.GetApplicationStatus(appId);
        captured.Should().NotBeNull();
        captured!.VerificationTin.Should().BeNull();
        appController.Response.Headers["Cache-Control"].ToString().Should().Be("private, no-store, no-cache");

        // 2. PublicApplicationsController: X-Applicant-Tin header is forwarded
        var httpCtxHeader = new DefaultHttpContext();
        httpCtxHeader.Request.Headers["X-Applicant-Tin"] = "123-456-789-000";
        appController.ControllerContext = new ControllerContext { HttpContext = httpCtxHeader };
        await appController.GetApplicationStatus(appId);
        captured!.VerificationTin.Should().Be("123-456-789-000");

        // 3. PublicProjectsController: query-string ?tin=... is ignored, header is forwarded
        var projQueryCtx = new DefaultHttpContext();
        projQueryCtx.Request.QueryString = new QueryString("?tin=123-456-789-000");
        var projController = new PublicProjectsController(mediatorMock.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = projQueryCtx }
        };
        await projController.GetApplicationStatus(appId);
        captured!.VerificationTin.Should().BeNull();

        var projHeaderCtx = new DefaultHttpContext();
        projHeaderCtx.Request.Headers["X-Applicant-Tin"] = "123-456-789-000";
        projController.ControllerContext = new ControllerContext { HttpContext = projHeaderCtx };
        await projController.GetApplicationStatus(appId);
        captured!.VerificationTin.Should().Be("123-456-789-000");
    }

    // ── M-3 & L-1: Public Rate Limiting & RFQ PDF Security Headers ───────────

    [Fact]
    public void M3_DashboardPublicEndpoints_DeclareExplicitRateLimitingPolicies()
    {
        static string? GetPolicy(Type controller, string methodName) =>
            controller.GetMethod(methodName)?.GetCustomAttribute<EnableRateLimitingAttribute>()?.PolicyName;

        GetPolicy(typeof(PublicProjectsController), nameof(PublicProjectsController.ValidateApplication)).Should().Be(PublicRateLimitPolicies.publicValidate);
        GetPolicy(typeof(PublicProjectsController), nameof(PublicProjectsController.SubmitApplication)).Should().Be(PublicRateLimitPolicies.publicApply);
        GetPolicy(typeof(PublicProjectsController), nameof(PublicProjectsController.GeneratePublicQuotation)).Should().Be(PublicRateLimitPolicies.publicQuotation);
        GetPolicy(typeof(PublicProjectsController), nameof(PublicProjectsController.DownloadPublicRfqDocument)).Should().Be(PublicRateLimitPolicies.publicRfqPdf);
        GetPolicy(typeof(PublicProjectsController), nameof(PublicProjectsController.GetApplicationStatus)).Should().Be(PublicRateLimitPolicies.publicStatus);
        GetPolicy(typeof(PublicApplicationsController), nameof(PublicApplicationsController.GetApplicationStatus)).Should().Be(PublicRateLimitPolicies.publicStatus);
        GetPolicy(typeof(AgencyController), nameof(AgencyController.GetLogo)).Should().Be(PublicRateLimitPolicies.publicRead);
    }

    [Fact]
    public async Task L1_DownloadPublicRfqDocument_SetsNoSniffAndCacheHeaders_AndRejectsDraftRfq()
    {
        using var db = CreateDb();
        var draftId = Guid.NewGuid();
        var approvedId = Guid.NewGuid();
        var docId = Guid.NewGuid();

        db.RFQs!.AddRange(
            new RFQ { Id = draftId, TenantId = tenantId, RFQNumber = "RFQ-D", Status = StatusEnum.Draft },
            new RFQ { Id = approvedId, TenantId = tenantId, RFQNumber = "RFQ-A", Status = StatusEnum.Approved });
        db.GeneratedDocuments!.Add(new GeneratedDocument
        {
            Id = docId,
            TenantId = tenantId,
            SourceDocumentId = approvedId,
            DocumentType = DocumentType.Rfq,
            Format = ExportFormat.Pdf,
            FileName = "RFQ_A.pdf",
            StoragePath = "2026/12/26/RFQ_A.pdf",
            GeneratedBy = "PublicPortal"
        });
        await db.SaveChangesAsync();

        var storageMock = new Mock<IDocumentStorageService>();
        storageMock.Setup(s => s.GetAsync("2026/12/26/RFQ_A.pdf", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Encoding.UTF8.GetBytes("%PDF-1.4 blank rfq"));

        var controller = new PublicProjectsController(Mock.Of<ISender>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        // Draft RFQ -> 404
        (await controller.DownloadPublicRfqDocument(draftId, CreateUow(db), storageMock.Object, CancellationToken.None))
            .Should().BeOfType<NotFoundObjectResult>();

        // Approved RFQ -> 200 with nosniff + cache headers (reusing existing generated document)
        var okRes = await controller.DownloadPublicRfqDocument(approvedId, CreateUow(db), storageMock.Object, CancellationToken.None);
        okRes.Should().BeOfType<FileContentResult>();
        controller.Response.Headers["X-Content-Type-Options"].ToString().Should().Be("nosniff");
        controller.Response.Headers["Cache-Control"].ToString().Should().Be("public, max-age=300");
    }

    // ── M-4: Anonymous Agency Logo Fail-Closed Tenant Resolution ─────────────

    [Fact]
    public async Task M4_AgencyController_GetLogo_FailsClosedWhenTenantUnresolved_AndReturnsLogoWhenResolved()
    {
        var letterheadMock = new Mock<IAgencyLetterheadService>();
        letterheadMock.Setup(l => l.GetLogoAsync(It.IsAny<CancellationToken>())).ReturnsAsync([0x89, 0x50, 0x4E, 0x47]);

        // 1. Unresolved tenant context -> 404, letterhead service NEVER called
        var unresolvedTenant = new Mock<ITenantContextService>();
        unresolvedTenant.SetupGet(t => t.IsResolved).Returns(false);
        unresolvedTenant.SetupGet(t => t.TenantId).Returns(Guid.Empty);

        var controllerUnresolved = new AgencyController(letterheadMock.Object, unresolvedTenant.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        (await controllerUnresolved.GetLogo(CancellationToken.None)).Should().BeOfType<NotFoundObjectResult>();
        letterheadMock.Verify(l => l.GetLogoAsync(It.IsAny<CancellationToken>()), Times.Never);

        // 2. Valid resolved tenant -> 200 PNG with nosniff header
        var resolvedTenant = new Mock<ITenantContextService>();
        resolvedTenant.SetupGet(t => t.IsResolved).Returns(true);
        resolvedTenant.SetupGet(t => t.TenantId).Returns(tenantId);

        var controllerResolved = new AgencyController(letterheadMock.Object, resolvedTenant.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        var ok = await controllerResolved.GetLogo(CancellationToken.None);
        ok.Should().BeOfType<FileContentResult>().Which.ContentType.Should().Be("image/png");
        controllerResolved.Response.Headers["X-Content-Type-Options"].ToString().Should().Be("nosniff");
        controllerResolved.Response.Headers["Cache-Control"].ToString().Should().Be("private, max-age=300");
    }
}

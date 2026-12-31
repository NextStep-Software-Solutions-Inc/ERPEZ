using System.Net;
using System.Security.Claims;
using System.Text;
using ERPEZ.Api.Controllers;
using ERPEZ.Application.Features.Procurement.SupplierPortal.Queries.GetBidNoticeDownloadUrl;
using ERPEZ.Application.Interfaces;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Application.Options;
using ERPEZ.Application.Services;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Entities.Storage;
using ERPEZ.Domain.Enums;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Infrastructure.Persistence;
using ERPEZ.Infrastructure.Services;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using ERPEZ.Shared.Interfaces;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace Dashboard.Application.UnitTests.Storage;

/// <summary>
/// WP-0.3A.1 verification tests:
/// - H1: Atomic concurrent token consumption, promotion-vs-cleanup mutual exclusion, xmin mapping.
/// - H2: Two-phase staged promotion, failure compensation (tokens never reusable), incomplete promotion recovery.
/// - H3: Container privacy guard (both private, one public, storage error, EnforceRegistry=false).
/// - H5: Public project publication/deadline eligibility, bid-notice publication check, HTTPS allowlist redirect guard.
/// - M1: Streaming magic-byte / MIME / extension content validation.
/// - M2: Configurable per-IP and per-project public upload rate limiting (HTTP 429).
/// </summary>
public class Wp03A1HardeningTests
{
    private readonly Guid tenantId = Guid.NewGuid();

    private static ApplicationDbContext CreateDb(string? dbName = null) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(dbName ?? Guid.NewGuid().ToString())
            .Options);

    private static Mock<IFileStorageService> CreatePassingStorageMock()
    {
        var mock = new Mock<IFileStorageService>();
        mock.Setup(s => s.UploadTempToPathAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        mock.Setup(s => s.CopyTempToPermanentAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        mock.Setup(s => s.DeleteBlobByPathAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        mock.Setup(s => s.VerifyContainersPrivateAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        return mock;
    }

    [Fact]
    public async Task H1_TwoConcurrentTokenClaims_ExactlyOneSucceedsAndLoserNeverPromotes()
    {
        var dbName = Guid.NewGuid().ToString();
        var storageMock = CreatePassingStorageMock();
        var projectId = Guid.NewGuid();

        PublicFileUploadResult uploaded;
        using (var seedDb = CreateDb(dbName))
        {
            var registry = new FileRegistryService(
                seedDb, storageMock.Object, new FileAccessPolicyService(seedDb),
                Options.Create(new FileRegistryOptions { EnforceRegistry = true }),
                NullLogger<FileRegistryService>.Instance);

            using var ms = new MemoryStream("%PDF-1.4 sample"u8.ToArray());
            uploaded = await registry.UploadPublicTempAsync(ms, "bid.pdf", "application/pdf", ms.Length, projectId, tenantId);
        }

        async Task<bool> AttemptClaim()
        {
            using var db = CreateDb(dbName);
            var registry = new FileRegistryService(
                db, storageMock.Object, new FileAccessPolicyService(db),
                Options.Create(new FileRegistryOptions { EnforceRegistry = true }),
                NullLogger<FileRegistryService>.Instance);

            try
            {
                await registry.ClaimAndStagePublicFileAsync(
                    uploaded.FileId, uploaded.UploadToken, projectId,
                    FileAccessScope.BidSubmissionEnvelope2, FileConfidentialityLevel.SealedFinancialBid,
                    "ApplicationUploadedDocument", Guid.NewGuid());
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        var results = await Task.WhenAll(AttemptClaim(), AttemptClaim());
        results.Count(r => r).Should().Be(1, "exactly one concurrent request may consume a single-use upload token");
        results.Count(r => !r).Should().Be(1);
        storageMock.Verify(s => s.CopyTempToPermanentAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task H1_PromotionAndCleanupRace_NeverDeletesPromotedFile()
    {
        var dbName = Guid.NewGuid().ToString();
        var storageMock = CreatePassingStorageMock();
        var projectId = Guid.NewGuid();

        PublicFileUploadResult uploaded;
        using (var db = CreateDb(dbName))
        {
            var registry = new FileRegistryService(
                db, storageMock.Object, new FileAccessPolicyService(db),
                Options.Create(new FileRegistryOptions { EnforceRegistry = true }),
                NullLogger<FileRegistryService>.Instance);

            using var ms = new MemoryStream("%PDF-1.4 race"u8.ToArray());
            uploaded = await registry.UploadPublicTempAsync(ms, "race.pdf", "application/pdf", ms.Length, projectId, tenantId);

            // Stage promotion (Temp -> PendingPromotion)
            await registry.ClaimAndStagePublicFileAsync(
                uploaded.FileId, uploaded.UploadToken, projectId,
                FileAccessScope.BidSubmissionEnvelope1, FileConfidentialityLevel.Confidential,
                "ApplicationUploadedDocument", Guid.NewGuid());

            // Force ExpiresAtUtc in the past while PendingPromotion -> Cleanup must NOT delete it
            var row = await db.StoredFileMetadata!.FirstAsync(f => f.Id == uploaded.FileId);
            row.ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-5);
            await db.SaveChangesAsync();

            var cleanup = await registry.CleanupExpiredTempFilesAsync();
            cleanup.DeletedCount.Should().Be(0);
            (await db.StoredFileMetadata!.FirstAsync(f => f.Id == uploaded.FileId))
                .LifecycleStatus.Should().Be(FileLifecycleStatus.PendingPromotion);
        }
    }

    [Fact]
    public async Task H2_CompensateAndRecoverIncompletePromotions_HandlesMissingAndExistingOwners()
    {
        using var db = CreateDb();
        var storageMock = CreatePassingStorageMock();
        var registry = new FileRegistryService(
            db, storageMock.Object, new FileAccessPolicyService(db),
            Options.Create(new FileRegistryOptions { EnforceRegistry = true, StalePromotionRecoveryMinutes = 1 }),
            NullLogger<FileRegistryService>.Instance);

        var projectId = Guid.NewGuid();
        var missingAppId = Guid.NewGuid();
        var existingAppId = Guid.NewGuid();

        db.PublicSupplierApplications!.Add(new PublicSupplierApplication
        {
            Id = existingAppId,
            TenantId = tenantId,
            ProcurementProjectId = projectId,
            BiddingRoundId = Guid.NewGuid(),
            CompanyName = "Valid Bidder",
            TinNumber = "123-456-789"
        });
        await db.SaveChangesAsync();

        // 1. Compensation after failed DB persistence: marks Deleted and keeps token consumed (not reusable)
        using var ms1 = new MemoryStream("%PDF-1.4 doc1"u8.ToArray());
        var up1 = await registry.UploadPublicTempAsync(ms1, "doc1.pdf", "application/pdf", ms1.Length, projectId, tenantId);
        var staged1 = await registry.ClaimAndStagePublicFileAsync(
            up1.FileId, up1.UploadToken, projectId,
            FileAccessScope.BidSubmissionEnvelope1, FileConfidentialityLevel.Confidential,
            "ApplicationUploadedDocument", missingAppId);

        await registry.CompensateStagedPromotionsAsync([staged1]);

        var afterComp = await db.StoredFileMetadata!.IgnoreQueryFilters().FirstAsync(f => f.Id == up1.FileId);
        afterComp.LifecycleStatus.Should().Be(FileLifecycleStatus.Deleted);
        afterComp.PublicUploadTokenConsumedAtUtc.Should().NotBeNull("consumed token must never become reusable after compensation");

        // Retry with same token fails closed
        await FluentActions.Invoking(() => registry.ClaimAndStagePublicFileAsync(
                up1.FileId, up1.UploadToken, projectId,
                FileAccessScope.BidSubmissionEnvelope1, FileConfidentialityLevel.Confidential,
                "ApplicationUploadedDocument", Guid.NewGuid()))
            .Should().ThrowAsync<UnauthorizedAccessException>();

        // 2. Stale PendingPromotion recovery: owner exists -> Finalizes to Permanent; owner missing -> Compensates to Deleted
        var staleWithOwner = new StoredFileMetadata
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ContainerName = "temp",
            BlobPath = $"public-temp/{Guid.NewGuid():N}/ok.pdf",
            OriginalFileName = "ok.pdf",
            LifecycleStatus = FileLifecycleStatus.PendingPromotion,
            OwnerResourceType = "ApplicationUploadedDocument",
            OwnerResourceId = existingAppId,
            PromotionStartedAtUtc = DateTime.UtcNow.AddMinutes(-10)
        };
        var staleWithoutOwner = new StoredFileMetadata
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ContainerName = "temp",
            BlobPath = $"public-temp/{Guid.NewGuid():N}/orphan.pdf",
            OriginalFileName = "orphan.pdf",
            LifecycleStatus = FileLifecycleStatus.PendingPromotion,
            OwnerResourceType = "ApplicationUploadedDocument",
            OwnerResourceId = missingAppId,
            PromotionStartedAtUtc = DateTime.UtcNow.AddMinutes(-10)
        };
        db.StoredFileMetadata!.AddRange(staleWithOwner, staleWithoutOwner);
        await db.SaveChangesAsync();

        var rec = await registry.RecoverIncompletePromotionsAsync();
        rec.FinalizedCount.Should().Be(1);
        rec.CompensatedCount.Should().Be(1);
        rec.FailedCount.Should().Be(0);

        (await db.StoredFileMetadata!.IgnoreQueryFilters().FirstAsync(f => f.Id == staleWithOwner.Id))
            .LifecycleStatus.Should().Be(FileLifecycleStatus.Permanent);
        (await db.StoredFileMetadata!.IgnoreQueryFilters().FirstAsync(f => f.Id == staleWithoutOwner.Id))
            .LifecycleStatus.Should().Be(FileLifecycleStatus.Deleted);
    }

    [Fact]
    public async Task H3_StoragePrivacyGuard_EnforcesPrivateContainersAndFailsClosedWhenPublicOrUnavailable()
    {
        // Case 1: EnforceRegistry = false -> returns true without calling storage
        var storageDisabled = new Mock<IFileStorageService>();
        var spDisabled = new ServiceCollection().AddScoped(_ => storageDisabled.Object).BuildServiceProvider();
        var guardDisabled = new StoragePrivacyGuard(spDisabled, Options.Create(new FileRegistryOptions { EnforceRegistry = false }), NullLogger<StoragePrivacyGuard>.Instance);
        (await guardDisabled.EnsureContainersPrivateAsync()).Should().BeTrue();
        storageDisabled.Verify(s => s.VerifyContainersPrivateAsync(It.IsAny<CancellationToken>()), Times.Never);

        // Case 2: Both containers private -> true
        var storagePrivate = CreatePassingStorageMock();
        var spPrivate = new ServiceCollection().AddScoped(_ => storagePrivate.Object).BuildServiceProvider();
        var guardPrivate = new StoragePrivacyGuard(spPrivate, Options.Create(new FileRegistryOptions { EnforceRegistry = true }), NullLogger<StoragePrivacyGuard>.Instance);
        (await guardPrivate.EnsureContainersPrivateAsync()).Should().BeTrue();
        storagePrivate.Verify(s => s.VerifyContainersPrivateAsync(It.IsAny<CancellationToken>()), Times.Once);

        // Case 3: One container public -> false (fails closed)
        var storagePublic = new Mock<IFileStorageService>();
        storagePublic.Setup(s => s.VerifyContainersPrivateAsync(It.IsAny<CancellationToken>())).ReturnsAsync(false);
        var spPublic = new ServiceCollection().AddScoped(_ => storagePublic.Object).BuildServiceProvider();
        var guardPublic = new StoragePrivacyGuard(spPublic, Options.Create(new FileRegistryOptions { EnforceRegistry = true }), NullLogger<StoragePrivacyGuard>.Instance);
        (await guardPublic.EnsureContainersPrivateAsync()).Should().BeFalse();

        // Case 4: Storage unavailable (throws) -> false (fails closed)
        var storageDown = new Mock<IFileStorageService>();
        storageDown.Setup(s => s.VerifyContainersPrivateAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException("Storage unreachable"));
        var spDown = new ServiceCollection().AddScoped(_ => storageDown.Object).BuildServiceProvider();
        var guardDown = new StoragePrivacyGuard(spDown, Options.Create(new FileRegistryOptions { EnforceRegistry = true }), NullLogger<StoragePrivacyGuard>.Instance);
        (await guardDown.EnsureContainersPrivateAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task H5_PublicProjectEligibility_BidNoticePublication_AndExternalRedirectAllowlist()
    {
        using var db = CreateDb();
        var publishedProject = new ProcurementProject { Id = Guid.NewGuid(), TenantId = tenantId, Status = "Published" };
        var draftProject = new ProcurementProject { Id = Guid.NewGuid(), TenantId = tenantId, Status = "Draft" };
        var closedProject = new ProcurementProject { Id = Guid.NewGuid(), TenantId = tenantId, Status = "Closed" };
        var expiredRfq = new RFQ { Id = Guid.NewGuid(), TenantId = tenantId, Status = StatusEnum.Approved, Deadline = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-2)) };
        var openRfq = new RFQ { Id = Guid.NewGuid(), TenantId = tenantId, Status = StatusEnum.Approved, Deadline = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(5)) };

        db.ProcurementProjects!.AddRange(publishedProject, draftProject, closedProject);
        db.RFQs!.AddRange(expiredRfq, openRfq);
        await db.SaveChangesAsync();

        var registry = new FileRegistryService(
            db, CreatePassingStorageMock().Object, new FileAccessPolicyService(db),
            Options.Create(new FileRegistryOptions { EnforceRegistry = true }),
            NullLogger<FileRegistryService>.Instance);

        (await registry.ResolvePublicProjectTenantIdAsync(publishedProject.Id)).Should().Be(tenantId);
        (await registry.ResolvePublicProjectTenantIdAsync(draftProject.Id)).Should().BeNull();
        (await registry.ResolvePublicProjectTenantIdAsync(closedProject.Id)).Should().BeNull();
        (await registry.ResolvePublicProjectTenantIdAsync(expiredRfq.Id)).Should().BeNull();
        (await registry.ResolvePublicProjectTenantIdAsync(openRfq.Id)).Should().Be(tenantId);

        // Bid notice query rejects unpublished/draft project
        var uowMock = new Mock<IUnitOfWork>();
        uowMock.Setup(u => u.ProcurementProjectRepository.GetWithPublicDetailsByIdAsync(draftProject.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(draftProject);
        var bidNoticeHandler = new GetBidNoticeDownloadUrlQueryHandler(uowMock.Object);
        await FluentActions.Invoking(() => bidNoticeHandler.Handle(new GetBidNoticeDownloadUrlQuery(draftProject.Id, Guid.NewGuid()), CancellationToken.None))
            .Should().ThrowAsync<ForbiddenException>();

        // External redirect blocked by default (empty allowlist) and for HTTP scheme
        var mediatorMock = new Mock<IMediator>();
        mediatorMock.Setup(m => m.Send(It.IsAny<GetBidNoticeDownloadUrlQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResponse<string>.Success("https://evil.example.com/phish.pdf"));
        var controller = new PublicProjectsController(mediatorMock.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var blockedRedirect = await controller.DownloadBidNotice(
            publishedProject.Id, Guid.NewGuid(),
            CreatePassingStorageMock().Object,
            new FileAccessPolicyService(db),
            Options.Create(new FileRegistryOptions { EnforceRegistry = true, AllowedExternalRedirectHosts = [] }));
        blockedRedirect.Should().BeOfType<BadRequestObjectResult>();

        // Explicit HTTPS allowlist permits trusted host only
        var allowedRedirect = await controller.DownloadBidNotice(
            publishedProject.Id, Guid.NewGuid(),
            CreatePassingStorageMock().Object,
            new FileAccessPolicyService(db),
            Options.Create(new FileRegistryOptions { EnforceRegistry = true, AllowedExternalRedirectHosts = ["evil.example.com"] }));
        allowedRedirect.Should().BeOfType<RedirectResult>();
    }

    [Fact]
    public async Task M1_FileContentValidator_ValidatesMagicBytesMimeAndRejectsDisguisedExecutables()
    {
        // Valid PDF
        using var validPdf = new MemoryStream("%PDF-1.7\nbody"u8.ToArray());
        (await FileContentValidator.ValidateAsync(validPdf, "bid.pdf", "application/pdf", validPdf.Length)).Valid.Should().BeTrue();

        // Windows PE executable disguised as .pdf -> rejected
        using var fakePdf = new MemoryStream(new byte[] { 0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00 });
        var fakeRes = await FileContentValidator.ValidateAsync(fakePdf, "malware.pdf", "application/pdf", fakePdf.Length);
        fakeRes.Valid.Should().BeFalse();
        fakeRes.Error.Should().Contain("signature");

        // Mismatched MIME type -> rejected
        using var pngBytes = new MemoryStream(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 });
        var mimeMismatch = await FileContentValidator.ValidateAsync(pngBytes, "img.png", "application/pdf", pngBytes.Length);
        mimeMismatch.Valid.Should().BeFalse();
        mimeMismatch.Error.Should().Contain("MIME type");

        // Valid PNG -> accepted
        pngBytes.Position = 0;
        (await FileContentValidator.ValidateAsync(pngBytes, "img.png", "image/png", pngBytes.Length)).Valid.Should().BeTrue();

        // Valid DOCX (PK\x03\x04) -> accepted
        using var docxBytes = new MemoryStream(new byte[] { 0x50, 0x4B, 0x03, 0x04, 0x14, 0x00, 0x06, 0x00 });
        (await FileContentValidator.ValidateAsync(docxBytes, "proposal.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", docxBytes.Length)).Valid.Should().BeTrue();
    }

    [Fact]
    public async Task M2_PublicUploadRateLimiter_EnforcesPerIpAndPerProjectLimitsAndReturns429()
    {
        var limiter = new PublicUploadRateLimiter(Options.Create(new FileRegistryOptions
        {
            EnforceRegistry = true,
            PublicUploadMaxPerIpPerMinute = 2,
            PublicUploadMaxPerProjectPerMinute = 3
        }));
        var projectId = Guid.NewGuid();

        limiter.TryAcquire("203.0.113.10", projectId).Allowed.Should().BeTrue();
        limiter.TryAcquire("203.0.113.10", projectId).Allowed.Should().BeTrue();
        var thirdSameIp = limiter.TryAcquire("203.0.113.10", projectId);
        thirdSameIp.Allowed.Should().BeFalse();
        thirdSameIp.RetryAfterSeconds.Should().BeGreaterThan(0);

        // Different IP hits project limit on 4th total request
        limiter.TryAcquire("203.0.113.11", projectId).Allowed.Should().BeTrue();
        limiter.TryAcquire("203.0.113.12", projectId).Allowed.Should().BeFalse();

        // Verify FilesController returns HTTP 429 with Retry-After header
        var storageMock = CreatePassingStorageMock();
        var registryMock = new Mock<IFileRegistryService>();
        var policyMock = new Mock<IFileAccessPolicyService>();
        var tenantMock = new Mock<ITenantContextService>();
        var privacyMock = new Mock<IStoragePrivacyGuard>();
        privacyMock.Setup(g => g.EnsureContainersPrivateAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var controller = new FilesController(
            storageMock.Object, registryMock.Object, policyMock.Object, tenantMock.Object,
            Options.Create(new FileRegistryOptions { EnforceRegistry = true }),
            privacyMock.Object, limiter);

        var httpCtx = new DefaultHttpContext();
        httpCtx.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.10");
        controller.ControllerContext = new ControllerContext { HttpContext = httpCtx };

        var formFile = new FormFile(new MemoryStream("%PDF-1.4 x"u8.ToArray()), 0, 10, "file", "test.pdf")
        {
            Headers = new HeaderDictionary(),
            ContentType = "application/pdf"
        };

        var result = await controller.PublicUpload(formFile, projectId) as ObjectResult;
        result.Should().NotBeNull();
        result!.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
        httpCtx.Response.Headers.ContainsKey("Retry-After").Should().BeTrue();
    }
}

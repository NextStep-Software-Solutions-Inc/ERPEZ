using System.Security.Claims;
using System.Text;
using ERPEZ.Api.Controllers;
using ERPEZ.Application.Interfaces;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Application.Options;
using ERPEZ.Domain.Entities.Storage;
using ERPEZ.Infrastructure.Persistence;
using ERPEZ.Infrastructure.Services;
using ERPEZ.Infrastructure.Services.DocumentGeneration.Storage;
using ERPEZ.Shared.Interfaces;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace Dashboard.Application.UnitTests.Storage;

/// <summary>
/// WP-0.3A: Centralized file registry, IFileAccessPolicyService authorization boundary,
/// SAS URL retirement, SealedFinancialBid fail-closed protection, opaque one-time public upload tokens,
/// idempotent temp cleanup recovery, filename sanitization, LocalFileDocumentStorage traversal guard,
/// and safe pre-WP-0.3C rollout activation boundary.
/// </summary>
public class Wp03FileRegistryAndStorageSecurityTests
{
    private readonly Guid tenantA = Guid.NewGuid();
    private readonly Guid tenantB = Guid.NewGuid();

    private static ApplicationDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    [Fact]
    public async Task AuthorizeAsync_CrossTenantDownloadAndDelete_ShouldDenyWith403()
    {
        using var db = CreateDb();
        var permFile = new StoredFileMetadata
        {
            Id = Guid.NewGuid(),
            TenantId = tenantA,
            ContainerName = "permanent",
            BlobPath = $"{tenantA:N}/doc.pdf",
            OriginalFileName = "doc.pdf",
            LifecycleStatus = FileLifecycleStatus.Permanent,
            AccessScope = FileAccessScope.TenantInternal,
            ConfidentialityLevel = FileConfidentialityLevel.Internal
        };
        var tempFile = new StoredFileMetadata
        {
            Id = Guid.NewGuid(),
            TenantId = tenantA,
            ContainerName = "temp",
            BlobPath = $"{tenantA:N}/tmp.pdf",
            OriginalFileName = "tmp.pdf",
            LifecycleStatus = FileLifecycleStatus.Temp,
            UploadedBySub = "user-a",
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(20)
        };
        db.StoredFileMetadata!.AddRange(permFile, tempFile);
        await db.SaveChangesAsync();

        var policy = new FileAccessPolicyService(db);
        var tenantBContext = new FileAccessContext(tenantB, "user-b", IsAuthenticated: true);

        var dl = await policy.AuthorizeAsync(permFile.Id, FileAccessOperation.Download, tenantBContext);
        dl.Allowed.Should().BeFalse();
        dl.HttpStatusCode.Should().Be(403);

        var del = await policy.AuthorizeAsync(tempFile.Id, FileAccessOperation.DeleteTemp, tenantBContext);
        del.Allowed.Should().BeFalse();
        del.HttpStatusCode.Should().Be(403);
    }

    [Fact]
    public async Task AuthorizeAsync_SameTenantNonUploaderTempDeleteAndPermanentTempDelete_ShouldDenyWith403()
    {
        using var db = CreateDb();
        var tempFile = new StoredFileMetadata
        {
            Id = Guid.NewGuid(),
            TenantId = tenantA,
            ContainerName = "temp",
            BlobPath = $"{tenantA:N}/tmp.pdf",
            OriginalFileName = "tmp.pdf",
            LifecycleStatus = FileLifecycleStatus.Temp,
            UploadedBySub = "uploader-1",
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(20)
        };
        var permFile = new StoredFileMetadata
        {
            Id = Guid.NewGuid(),
            TenantId = tenantA,
            ContainerName = "permanent",
            BlobPath = $"{tenantA:N}/perm.pdf",
            OriginalFileName = "perm.pdf",
            LifecycleStatus = FileLifecycleStatus.Permanent
        };
        db.StoredFileMetadata!.AddRange(tempFile, permFile);
        await db.SaveChangesAsync();

        var policy = new FileAccessPolicyService(db);

        // Another user in the same tenant cannot delete uploader-1's temp file
        var otherUserDecision = await policy.AuthorizeAsync(
            tempFile.Id,
            FileAccessOperation.DeleteTemp,
            new FileAccessContext(tenantA, "other-user-2", IsAuthenticated: true));
        otherUserDecision.Allowed.Should().BeFalse();
        otherUserDecision.HttpStatusCode.Should().Be(403);

        // Original uploader CAN delete own temp file
        var ownerDecision = await policy.AuthorizeAsync(
            tempFile.Id,
            FileAccessOperation.DeleteTemp,
            new FileAccessContext(tenantA, "uploader-1", IsAuthenticated: true));
        ownerDecision.Allowed.Should().BeTrue();

        // Permanent file cannot be deleted via DeleteTemp
        var permDelDecision = await policy.AuthorizeAsync(
            permFile.Id,
            FileAccessOperation.DeleteTemp,
            new FileAccessContext(tenantA, "uploader-1", IsAuthenticated: true));
        permDelDecision.Allowed.Should().BeFalse();
        permDelDecision.HttpStatusCode.Should().Be(403);
    }

    [Fact]
    public async Task AuthorizeAsync_UnknownDeletedMissingAndQuarantinedFiles_ShouldFailClosed()
    {
        using var db = CreateDb();
        var quarantined = new StoredFileMetadata
        {
            Id = Guid.NewGuid(),
            TenantId = null,
            ContainerName = "permanent",
            BlobPath = "legacy_orphan.pdf",
            OriginalFileName = "legacy_orphan.pdf",
            LifecycleStatus = FileLifecycleStatus.QuarantinedLegacy
        };
        var missing = new StoredFileMetadata
        {
            Id = Guid.NewGuid(),
            TenantId = tenantA,
            ContainerName = "permanent",
            BlobPath = "missing.pdf",
            OriginalFileName = "missing.pdf",
            LifecycleStatus = FileLifecycleStatus.MissingBlob
        };
        var deleted = new StoredFileMetadata
        {
            Id = Guid.NewGuid(),
            TenantId = tenantA,
            ContainerName = "permanent",
            BlobPath = "deleted.pdf",
            OriginalFileName = "deleted.pdf",
            LifecycleStatus = FileLifecycleStatus.Deleted,
            IsDeleted = true
        };
        db.StoredFileMetadata!.AddRange(quarantined, missing, deleted);
        await db.SaveChangesAsync();

        var policy = new FileAccessPolicyService(db);
        var ctx = new FileAccessContext(tenantA, "user-a", IsAuthenticated: true);

        (await policy.AuthorizeAsync(Guid.NewGuid(), FileAccessOperation.Download, ctx))
            .Should().Match<FileAccessDecision>(d => !d.Allowed && d.HttpStatusCode == 404);

        (await policy.AuthorizeAsync(quarantined.Id, FileAccessOperation.Download, ctx))
            .Should().Match<FileAccessDecision>(d => !d.Allowed && d.HttpStatusCode == 403);

        (await policy.AuthorizeAsync(missing.Id, FileAccessOperation.Download, ctx))
            .Should().Match<FileAccessDecision>(d => !d.Allowed && d.HttpStatusCode == 404);

        (await policy.AuthorizeAsync(deleted.Id, FileAccessOperation.Download, ctx))
            .Should().Match<FileAccessDecision>(d => !d.Allowed && d.HttpStatusCode == 404);
    }

    [Fact]
    public async Task AuthorizeAsync_GlobalTemplateAndPublicNotice_EnforceReadOnlyAndProjectBinding()
    {
        using var db = CreateDb();
        var projectId = Guid.NewGuid();
        var globalTemplate = new StoredFileMetadata
        {
            Id = Guid.NewGuid(),
            TenantId = null,
            ContainerName = "permanent",
            BlobPath = "global_template.pdf",
            OriginalFileName = "financial_bid_form.pdf",
            LifecycleStatus = FileLifecycleStatus.Permanent,
            AccessScope = FileAccessScope.GlobalTemplate,
            ConfidentialityLevel = FileConfidentialityLevel.Public
        };
        var publicNotice = new StoredFileMetadata
        {
            Id = Guid.NewGuid(),
            TenantId = tenantA,
            ContainerName = "permanent",
            BlobPath = $"{tenantA:N}/notice.pdf",
            OriginalFileName = "bid_notice.pdf",
            LifecycleStatus = FileLifecycleStatus.Permanent,
            AccessScope = FileAccessScope.PublicNotice,
            ConfidentialityLevel = FileConfidentialityLevel.Public,
            OwnerResourceType = "ProcurementProject",
            OwnerResourceId = projectId
        };
        db.StoredFileMetadata!.AddRange(globalTemplate, publicNotice);
        await db.SaveChangesAsync();

        var policy = new FileAccessPolicyService(db);

        // Global template readable by any tenant or public portal, but cannot be deleted
        (await policy.AuthorizeAsync(globalTemplate.Id, FileAccessOperation.Download, new FileAccessContext(tenantB, "user-b", IsAuthenticated: true)))
            .Allowed.Should().BeTrue();
        (await policy.AuthorizeAsync(globalTemplate.Id, FileAccessOperation.Download, new FileAccessContext(null, null, IsAuthenticated: false, IsPublicPortalRequest: true)))
            .Allowed.Should().BeTrue();
        (await policy.AuthorizeAsync(globalTemplate.Id, FileAccessOperation.DeleteTemp, new FileAccessContext(tenantB, "user-b", IsAuthenticated: true)))
            .Allowed.Should().BeFalse();

        // Public notice readable for matching project, denied for wrong project
        (await policy.AuthorizeAsync(publicNotice.Id, FileAccessOperation.Download, new FileAccessContext(null, null, IsAuthenticated: false, IsPublicPortalRequest: true, ExpectedProjectId: projectId)))
            .Allowed.Should().BeTrue();
        (await policy.AuthorizeAsync(publicNotice.Id, FileAccessOperation.Download, new FileAccessContext(null, null, IsAuthenticated: false, IsPublicPortalRequest: true, ExpectedProjectId: Guid.NewGuid())))
            .Should().Match<FileAccessDecision>(d => !d.Allowed && d.HttpStatusCode == 403);
    }

    [Fact]
    public async Task AuthorizeAsync_SealedFinancialBidAndSasUrlRetirement_AlwaysFailClosed()
    {
        using var db = CreateDb();
        var env2File = new StoredFileMetadata
        {
            Id = Guid.NewGuid(),
            TenantId = tenantA,
            ContainerName = "permanent",
            BlobPath = $"{tenantA:N}/env2_bid.pdf",
            OriginalFileName = "financial_proposal.pdf",
            LifecycleStatus = FileLifecycleStatus.Permanent,
            AccessScope = FileAccessScope.BidSubmissionEnvelope2,
            ConfidentialityLevel = FileConfidentialityLevel.SealedFinancialBid
        };
        var normalFile = new StoredFileMetadata
        {
            Id = Guid.NewGuid(),
            TenantId = tenantA,
            ContainerName = "permanent",
            BlobPath = $"{tenantA:N}/normal.pdf",
            OriginalFileName = "normal.pdf",
            LifecycleStatus = FileLifecycleStatus.Permanent,
            AccessScope = FileAccessScope.TenantInternal,
            ConfidentialityLevel = FileConfidentialityLevel.Internal
        };
        db.StoredFileMetadata!.AddRange(env2File, normalFile);
        await db.SaveChangesAsync();

        var policy = new FileAccessPolicyService(db);
        var sameTenantCtx = new FileAccessContext(tenantA, "bac-user", IsAuthenticated: true);

        // SealedFinancialBid fails closed for download and preview until WP-0.4
        (await policy.AuthorizeAsync(env2File.Id, FileAccessOperation.Download, sameTenantCtx))
            .Should().Match<FileAccessDecision>(d => !d.Allowed && d.HttpStatusCode == 403 && d.Reason.Contains("Envelope 2"));
        (await policy.AuthorizeAsync(env2File.Id, FileAccessOperation.Preview, sameTenantCtx))
            .Should().Match<FileAccessDecision>(d => !d.Allowed && d.HttpStatusCode == 403);

        // Raw SAS URL generation is retired (410 Gone) even for normal same-tenant files
        (await policy.AuthorizeAsync(normalFile.Id, FileAccessOperation.GenerateDownloadUrl, sameTenantCtx))
            .Should().Match<FileAccessDecision>(d => !d.Allowed && d.HttpStatusCode == 410);

        // AzureBlobStorageService.GetDownloadUrlAsync never mints SAS tokens
        var azureOptions = Options.Create(new AzureBlobStorageOptions { ConnectionString = "UseDevelopmentStorage=true" });
        var blobService = new AzureBlobStorageService(azureOptions, NullLogger<AzureBlobStorageService>.Instance);
        var url = await blobService.GetDownloadUrlAsync(normalFile.Id, TimeSpan.FromMinutes(30));
        url.Should().Be($"/files/download/{normalFile.Id}");
        url.Should().NotContain("sig=");
        url.Should().NotContain("blob.core.windows.net");
    }

    [Fact]
    public async Task PublicUploadTokens_EnforceProjectBindingExpiryAndSingleUseAtomicConsumption()
    {
        using var db = CreateDb();
        var storageMock = new Mock<IFileStorageService>();
        storageMock.Setup(s => s.UploadTempToPathAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        storageMock.Setup(s => s.PromoteBlobByPathAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        storageMock.Setup(s => s.CopyTempToPermanentAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        storageMock.Setup(s => s.DeleteBlobByPathAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var policy = new FileAccessPolicyService(db);
        var registry = new FileRegistryService(
            db,
            storageMock.Object,
            policy,
            Options.Create(new FileRegistryOptions { EnforceRegistry = true, TempUploadExpiryMinutes = 30 }),
            NullLogger<FileRegistryService>.Instance);

        var projectId = Guid.NewGuid();
        var otherProjectId = Guid.NewGuid();
        var applicationId = Guid.NewGuid();

        using var ms = new MemoryStream(Encoding.UTF8.GetBytes("bid pdf bytes"));
        var uploaded = await registry.UploadPublicTempAsync(ms, "bid.pdf", "application/pdf", ms.Length, projectId, tenantA);

        // Raw token must NOT be persisted in DB; only SHA-256 hash is stored
        var stored = await db.StoredFileMetadata!.FirstAsync(f => f.Id == uploaded.FileId);
        stored.PublicUploadTokenHash.Should().NotBeNullOrWhiteSpace();
        stored.PublicUploadTokenHash.Should().NotBe(uploaded.UploadToken);
        stored.PublicUploadTokenHash.Should().Be(FileAccessPolicyService.ComputeTokenSha256Hex(uploaded.UploadToken));

        // 1. Missing/wrong token fails closed
        var badTokenAct = () => registry.PromotePublicFileAsync(uploaded.FileId, "wrong-token", projectId, FileAccessScope.BidSubmissionEnvelope2, FileConfidentialityLevel.SealedFinancialBid, "ApplicationUploadedDocument", applicationId);
        await badTokenAct.Should().ThrowAsync<UnauthorizedAccessException>().WithMessage("*Invalid or missing*");

        // 2. Cross-project claim fails closed even with valid token
        var wrongProjectAct = () => registry.PromotePublicFileAsync(uploaded.FileId, uploaded.UploadToken, otherProjectId, FileAccessScope.BidSubmissionEnvelope2, FileConfidentialityLevel.SealedFinancialBid, "ApplicationUploadedDocument", applicationId);
        await wrongProjectAct.Should().ThrowAsync<UnauthorizedAccessException>().WithMessage("*not bound to the target procurement project*");

        // 3. Valid token promotes atomically and marks SealedFinancialBid
        var promoted = await registry.PromotePublicFileAsync(uploaded.FileId, uploaded.UploadToken, projectId, FileAccessScope.BidSubmissionEnvelope2, FileConfidentialityLevel.SealedFinancialBid, "ApplicationUploadedDocument", applicationId);
        promoted.Url.Should().Be($"/files/download/{uploaded.FileId}");

        var afterPromote = await db.StoredFileMetadata!.FirstAsync(f => f.Id == uploaded.FileId);
        afterPromote.LifecycleStatus.Should().Be(FileLifecycleStatus.Permanent);
        afterPromote.ConfidentialityLevel.Should().Be(FileConfidentialityLevel.SealedFinancialBid);
        afterPromote.PublicUploadTokenConsumedAtUtc.Should().NotBeNull();

        // 4. Token reuse fails closed
        var reuseAct = () => registry.PromotePublicFileAsync(uploaded.FileId, uploaded.UploadToken, projectId, FileAccessScope.BidSubmissionEnvelope2, FileConfidentialityLevel.SealedFinancialBid, "ApplicationUploadedDocument", applicationId);
        await reuseAct.Should().ThrowAsync<UnauthorizedAccessException>();

        // 5. Expired token fails closed
        using var ms2 = new MemoryStream(Encoding.UTF8.GetBytes("expired"));
        var expiredUpload = await registry.UploadPublicTempAsync(ms2, "old.pdf", "application/pdf", ms2.Length, projectId, tenantA);
        var expRow = await db.StoredFileMetadata!.FirstAsync(f => f.Id == expiredUpload.FileId);
        expRow.ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);
        await db.SaveChangesAsync();

        var expiredAct = () => registry.PromotePublicFileAsync(expiredUpload.FileId, expiredUpload.UploadToken, projectId, FileAccessScope.BidSubmissionEnvelope1, FileConfidentialityLevel.Confidential, "ApplicationUploadedDocument", applicationId);
        await expiredAct.Should().ThrowAsync<UnauthorizedAccessException>().WithMessage("*expired*");
    }

    [Fact]
    public async Task CleanupExpiredTempFilesAsync_HandlesPartialBlobFailureAndNeverDeletesPromotedFiles()
    {
        using var db = CreateDb();
        var expiredOk = new StoredFileMetadata
        {
            Id = Guid.NewGuid(),
            TenantId = tenantA,
            ContainerName = "temp",
            BlobPath = $"{tenantA:N}/expired_ok.pdf",
            OriginalFileName = "expired_ok.pdf",
            LifecycleStatus = FileLifecycleStatus.Temp,
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-5)
        };
        var expiredFail = new StoredFileMetadata
        {
            Id = Guid.NewGuid(),
            TenantId = tenantA,
            ContainerName = "temp",
            BlobPath = $"{tenantA:N}/expired_fail.pdf",
            OriginalFileName = "expired_fail.pdf",
            LifecycleStatus = FileLifecycleStatus.Temp,
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-5)
        };
        var promoted = new StoredFileMetadata
        {
            Id = Guid.NewGuid(),
            TenantId = tenantA,
            ContainerName = "permanent",
            BlobPath = $"{tenantA:N}/promoted.pdf",
            OriginalFileName = "promoted.pdf",
            LifecycleStatus = FileLifecycleStatus.Permanent,
            ExpiresAtUtc = null
        };
        db.StoredFileMetadata!.AddRange(expiredOk, expiredFail, promoted);
        await db.SaveChangesAsync();

        var storageMock = new Mock<IFileStorageService>();
        storageMock.Setup(s => s.DeleteBlobByPathAsync("temp", expiredOk.BlobPath, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        storageMock.Setup(s => s.DeleteBlobByPathAsync("temp", expiredFail.BlobPath, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("Transient Azurite failure"));

        var registry = new FileRegistryService(
            db,
            storageMock.Object,
            new FileAccessPolicyService(db),
            Options.Create(new FileRegistryOptions { EnforceRegistry = true }),
            NullLogger<FileRegistryService>.Instance);

        var result = await registry.CleanupExpiredTempFilesAsync();

        result.DeletedCount.Should().Be(1);
        result.FailedCount.Should().Be(1);

        (await db.StoredFileMetadata!.IgnoreQueryFilters().FirstAsync(f => f.Id == expiredOk.Id)).LifecycleStatus.Should().Be(FileLifecycleStatus.Deleted);
        // Failed blob delete keeps metadata in PendingCleanup with a bounded lease so another worker can reclaim and retry after lease expiry
        var failedRow = await db.StoredFileMetadata!.FirstAsync(f => f.Id == expiredFail.Id);
        failedRow.LifecycleStatus.Should().Be(FileLifecycleStatus.PendingCleanup);
        failedRow.CleanupClaimToken.Should().NotBeNullOrWhiteSpace();
        failedRow.CleanupClaimExpiresAtUtc.Should().NotBeNull();
        // Promoted permanent file is never touched
        (await db.StoredFileMetadata!.FirstAsync(f => f.Id == promoted.Id)).LifecycleStatus.Should().Be(FileLifecycleStatus.Permanent);
        storageMock.Verify(s => s.DeleteBlobByPathAsync("permanent", It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void SanitizeFileName_And_TenantBlobPath_And_TenantInvariant_AreEnforced()
    {
        AzureBlobStorageService.SanitizeFileName("../../etc/passwd").Should().Be("passwd");
        AzureBlobStorageService.SanitizeFileName("Newline_Lyra_Pro_(TT-8623Q)_w/_Intel.pdf")
            .Should().NotContain("/").And.NotContain("\\").And.EndWith(".pdf");

        var fileId = Guid.NewGuid();
        var path = AzureBlobStorageService.BuildTenantBlobPath(tenantA, fileId, "report/2026.pdf");
        path.Should().StartWith($"{tenantA:N}/{fileId:N}/");

        var invalidMeta = new StoredFileMetadata
        {
            Id = Guid.NewGuid(),
            TenantId = null,
            AccessScope = FileAccessScope.TenantInternal,
            LifecycleStatus = FileLifecycleStatus.Permanent
        };
        var act = () => invalidMeta.EnsureTenantInvariant();
        act.Should().Throw<InvalidOperationException>().WithMessage("*tenant ownership invariant*");
    }

    [Fact]
    public async Task LocalFileDocumentStorage_BlocksPathTraversal_AndPreservesLegitimateGeneratedDocuments()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"erpez-doc-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["DocumentStorage:LocalPath"] = tempRoot })
                .Build();
            var storage = new LocalFileDocumentStorage(config);

            // Legitimate SaveAsync + GetAsync round-trip works
            var payload = Encoding.UTF8.GetBytes("%PDF-1.4 test");
            var relPath = await storage.SaveAsync(payload, "NOA-2026-001.pdf");
            var readBack = await storage.GetAsync(relPath);
            readBack.Should().Equal(payload);

            // Path traversal attempts fail closed with UnauthorizedAccessException
            await FluentActions.Invoking(() => storage.GetAsync("../outside.pdf"))
                .Should().ThrowAsync<UnauthorizedAccessException>();
            await FluentActions.Invoking(() => storage.GetAsync("2026/../../outside.pdf"))
                .Should().ThrowAsync<UnauthorizedAccessException>();
            await FluentActions.Invoking(() => storage.GetAsync("/etc/passwd"))
                .Should().ThrowAsync<UnauthorizedAccessException>();
            await FluentActions.Invoking(() => storage.GetAsync(@"C:\Windows\win.ini"))
                .Should().ThrowAsync<UnauthorizedAccessException>();
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task FilesController_WhenRegistryNotActivated_FailsClosedWith503InsteadOfExposingLegacyIdor()
    {
        var storageMock = new Mock<IFileStorageService>();
        var registryMock = new Mock<IFileRegistryService>();
        var policyMock = new Mock<IFileAccessPolicyService>();
        var tenantMock = new Mock<ITenantContextService>();
        tenantMock.Setup(t => t.TenantId).Returns(tenantA);

        var controller = new FilesController(
            storageMock.Object,
            registryMock.Object,
            policyMock.Object,
            tenantMock.Object,
            Options.Create(new FileRegistryOptions { EnforceRegistry = false }));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "user-1")], "TestAuth"))
            }
        };

        var dlResult = await controller.Download(Guid.NewGuid()) as ObjectResult;
        dlResult.Should().NotBeNull();
        dlResult!.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);

        var urlResult = await controller.GetDownloadUrl(Guid.NewGuid()) as ObjectResult;
        urlResult.Should().NotBeNull();
        urlResult!.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);

        var delResult = await controller.DeleteTempFile(Guid.NewGuid()) as ObjectResult;
        delResult.Should().NotBeNull();
        delResult!.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);

        storageMock.Verify(s => s.GetFileAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        storageMock.Verify(s => s.GetDownloadUrlAsync(It.IsAny<Guid>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()), Times.Never);
        storageMock.Verify(s => s.DeleteTempFileAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}

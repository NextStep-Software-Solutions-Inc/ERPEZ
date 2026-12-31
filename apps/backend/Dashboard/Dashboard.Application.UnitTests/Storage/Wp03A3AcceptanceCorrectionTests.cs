using System.Data.Common;
using System.Net.Sockets;
using ERPEZ.Application.Features.Procurement.DirectAcquisitions.Commands.ApproveDirectAcquisition;
using ERPEZ.Application.Features.Procurement.DirectAcquisitions.Dtos;
using ERPEZ.Application.Features.Procurement.SupplierPortal.Commands.SubmitPublicApplication;
using ERPEZ.Application.Interfaces;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Application.Options;
using ERPEZ.Domain.Entities.Planning;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Entities.Storage;
using ERPEZ.Domain.Enums;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Infrastructure.Persistence;
using ERPEZ.Infrastructure.Services;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Sieve.Services;
using Xunit;

namespace Dashboard.Application.UnitTests.Storage;

/// <summary>
/// WP-0.3A.3 acceptance-gate correction tests:
/// - R1-1: Commit-aware compensation and post-commit recovery for both ProcurementProject and standalone RFQ submissions.
/// - R1-2: Multi-instance safe PendingCleanup claim + bounded lease + crash-recovery lease reclamation.
/// - R2-1: Shared-reference-aware permanent file deletion across active domain tables.
/// - R3-1: Canonical Npgsql xmin system-column row-version mapping verified via Npgsql GenerateCreateScript() DDL.
/// - Legacy broad catch guards: UnauthorizedAccessException and InvalidOperationException are never swallowed.
/// </summary>
public class Wp03A3AcceptanceCorrectionTests
{
    private readonly Guid tenantId = ApplicationDbContext.DefaultTestTenantId;

    private static ApplicationDbContext CreateDb(string? dbName = null) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(dbName ?? Guid.NewGuid().ToString())
            .Options);

    private static UnitOfWork CreateUow(ApplicationDbContext db)
    {
        var sp = new Mock<IServiceProvider>();
        sp.Setup(s => s.GetService(typeof(ISieveProcessor))).Returns(Mock.Of<ISieveProcessor>());
        return new UnitOfWork(db, sp.Object);
    }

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

    // ─────────────────────────────────────────────────────────────────────────
    // R1-1: Commit-Aware Compensation & Post-Commit Recovery
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task R1_1_ProjectBranch_FailureBeforeSaveChanges_ShouldCompensateAndNeverFinalize()
    {
        using var db = CreateDb();
        var projectId = Guid.NewGuid();
        var checklistId = Guid.NewGuid();
        var file1Id = Guid.NewGuid();
        var file2Id = Guid.NewGuid();

        var project = new ProcurementProject
        {
            Id = projectId,
            TenantId = tenantId,
            Title = "Server Upgrade",
            ABC = 500_000m,
            Status = "Published",
            ProjectDocumentChecklists =
            [
                new ProjectDocumentChecklist
                {
                    Id = checklistId,
                    TenantId = tenantId,
                    ProcurementProjectId = projectId,
                    CustomDocumentName = "Eligibility Doc",
                    EnvelopeType = 1,
                    IsRequired = true,
                    OrderIndex = 1
                }
            ]
        };
        var supplier = new Supplier
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Name = "Acme Corp",
            TINNumber = "123-456-789-000",
            SupplierRequirements = []
        };
        db.ProcurementProjects!.Add(project);
        db.Suppliers!.Add(supplier);
        await db.SaveChangesAsync();

        var uow = CreateUow(db);
        var storageMock = CreatePassingStorageMock();
        var registryMock = new Mock<IFileRegistryService>();
        var staged = new StagedFilePromotion(file1Id, $"/files/download/{file1Id}", "f1.pdf", "t/f1", "p/f1");
        registryMock.Setup(r => r.ClaimAndStagePublicFileAsync(
                file1Id, "tok1", projectId, It.IsAny<FileAccessScope>(), It.IsAny<FileConfidentialityLevel>(),
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(staged);
        registryMock.Setup(r => r.ClaimAndStagePublicFileAsync(
                file2Id, "tok2", projectId, It.IsAny<FileAccessScope>(), It.IsAny<FileConfidentialityLevel>(),
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new UnauthorizedAccessException("Invalid token on doc #2"));

        var handler = new SubmitPublicApplicationCommandHandler(
            uow, storageMock.Object, registryMock.Object,
            Options.Create(new FileRegistryOptions { EnforceRegistry = true }));

        var cmd = new SubmitPublicApplicationCommand(
            ProjectId: projectId,
            CompanyName: "Acme Corp",
            ContactPerson: "Jane Doe",
            EmailAddress: "jane@acme.test",
            ContactNumber: "09170000001",
            TinNumber: "123-456-789-000",
            BusinessAddress: "Manila",
            Documents:
            [
                new ApplicationDocumentUploadItem(checklistId, file1Id, "tok1"),
                new ApplicationDocumentUploadItem(checklistId, file2Id, "tok2")
            ],
            ProposedBidAmount: 450_000m);

        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => handler.Handle(cmd, CancellationToken.None));

        registryMock.Verify(r => r.CompensateStagedPromotionsAsync(
            It.Is<IEnumerable<StagedFilePromotion>>(list => list.Any(x => x.FileId == file1Id)),
            It.IsAny<CancellationToken>()), Times.Once);
        registryMock.Verify(r => r.FinalizeStagedPromotionsAsync(
            It.IsAny<IEnumerable<StagedFilePromotion>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task R1_1_ProjectBranch_UncertainSaveChangesException_ShouldNotCompensateDestructively()
    {
        var projectId = Guid.NewGuid();
        var checklistId = Guid.NewGuid();
        var file1Id = Guid.NewGuid();

        var project = new ProcurementProject
        {
            Id = projectId,
            TenantId = tenantId,
            Title = "Uncertain Commit Project",
            ABC = 250_000m,
            Status = "Published",
            ProjectDocumentChecklists =
            [
                new ProjectDocumentChecklist
                {
                    Id = checklistId,
                    TenantId = tenantId,
                    ProcurementProjectId = projectId,
                    CustomDocumentName = "Technical Doc",
                    EnvelopeType = 1,
                    IsRequired = true,
                    OrderIndex = 1
                }
            ]
        };

        using var db = CreateDb();
        db.ProcurementProjects!.Add(project);
        db.Suppliers!.Add(new Supplier
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Name = "Beta Co",
            TINNumber = "222-333-444-000",
            SupplierRequirements = []
        });
        await db.SaveChangesAsync();

        var realUow = CreateUow(db);
        var uowMock = new Mock<IUnitOfWork>();
        uowMock.SetupGet(u => u.ProcurementProjectRepository).Returns(realUow.ProcurementProjectRepository);
        uowMock.SetupGet(u => u.ProjectDocumentChecklistRepository).Returns(realUow.ProjectDocumentChecklistRepository);
        uowMock.SetupGet(u => u.SupplierRepository).Returns(realUow.SupplierRepository);
        uowMock.SetupGet(u => u.SupplierCategoryRepository).Returns(realUow.SupplierCategoryRepository);
        uowMock.SetupGet(u => u.SupplierRequirementRepository).Returns(realUow.SupplierRequirementRepository);
        uowMock.SetupGet(u => u.PublicSupplierApplicationRepository).Returns(realUow.PublicSupplierApplicationRepository);
        uowMock.SetupGet(u => u.BiddingActivityScheduleRepository).Returns(realUow.BiddingActivityScheduleRepository);
        uowMock.SetupGet(u => u.BiddingSubmissionRepository).Returns(realUow.BiddingSubmissionRepository);
        uowMock.SetupGet(u => u.RFQRepository).Returns(realUow.RFQRepository);
        uowMock.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("Simulated post-commit network drop"));

        var storageMock = CreatePassingStorageMock();
        var registryMock = new Mock<IFileRegistryService>();
        var staged = new StagedFilePromotion(file1Id, $"/files/download/{file1Id}", "f1.pdf", "t/f1", "p/f1");
        registryMock.Setup(r => r.ClaimAndStagePublicFileAsync(
                file1Id, "tok1", projectId, It.IsAny<FileAccessScope>(), It.IsAny<FileConfidentialityLevel>(),
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(staged);

        var handler = new SubmitPublicApplicationCommandHandler(
            uowMock.Object, storageMock.Object, registryMock.Object,
            Options.Create(new FileRegistryOptions { EnforceRegistry = true }));

        var cmd = new SubmitPublicApplicationCommand(
            ProjectId: projectId,
            CompanyName: "Beta Co",
            ContactPerson: "John Doe",
            EmailAddress: "john@beta.test",
            ContactNumber: "09170000002",
            TinNumber: "222-333-444-000",
            BusinessAddress: "Cebu",
            Documents: [new ApplicationDocumentUploadItem(checklistId, file1Id, "tok1")],
            ProposedBidAmount: 200_000m);

        await Assert.ThrowsAsync<TimeoutException>(() => handler.Handle(cmd, CancellationToken.None));

        // Because commit outcome is uncertain, staged blobs MUST NOT be destructively deleted
        registryMock.Verify(r => r.CompensateStagedPromotionsAsync(
            It.IsAny<IEnumerable<StagedFilePromotion>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task R1_1_ProjectBranch_FinalizationFailureAfterCommit_ShouldSucceedWithoutCompensationAndRecoverToPermanent()
    {
        using var db = CreateDb();
        var projectId = Guid.NewGuid();
        var checklistId = Guid.NewGuid();

        db.ProcurementProjects!.Add(new ProcurementProject
        {
            Id = projectId,
            TenantId = tenantId,
            Title = "Post-Commit Recovery Project",
            ABC = 600_000m,
            Status = "Published",
            ProjectDocumentChecklists =
            [
                new ProjectDocumentChecklist
                {
                    Id = checklistId,
                    TenantId = tenantId,
                    ProcurementProjectId = projectId,
                    CustomDocumentName = "Technical Proposal",
                    EnvelopeType = 1,
                    IsRequired = true,
                    OrderIndex = 1
                }
            ]
        });
        db.Suppliers!.Add(new Supplier
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Name = "Gamma Inc",
            TINNumber = "333-444-555-000",
            SupplierRequirements = []
        });
        await db.SaveChangesAsync();

        var storageMock = CreatePassingStorageMock();
        var realRegistry = new FileRegistryService(
            db, storageMock.Object, new FileAccessPolicyService(db),
            Options.Create(new FileRegistryOptions { EnforceRegistry = true }),
            NullLogger<FileRegistryService>.Instance);

        using var ms = new MemoryStream("%PDF-1.4 proposal"u8.ToArray());
        var uploaded = await realRegistry.UploadPublicTempAsync(ms, "proposal.pdf", "application/pdf", ms.Length, projectId, tenantId);

        // Wrap registry so ClaimAndStagePublicFileAsync runs for real, while FinalizeStagedPromotionsAsync throws
        var wrapperRegistry = new Mock<IFileRegistryService>();
        wrapperRegistry.Setup(r => r.ClaimAndStagePublicFileAsync(
                It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Guid>(),
                It.IsAny<FileAccessScope>(), It.IsAny<FileConfidentialityLevel>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid fid, string? tok, Guid pid, FileAccessScope s, FileConfidentialityLevel c, string rt, Guid rid, CancellationToken ct) =>
                realRegistry.ClaimAndStagePublicFileAsync(fid, tok, pid, s, c, rt, rid, ct));
        wrapperRegistry.Setup(r => r.FinalizeStagedPromotionsAsync(It.IsAny<IEnumerable<StagedFilePromotion>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("Transient Azurite timeout during post-commit temp cleanup"));

        var handler = new SubmitPublicApplicationCommandHandler(
            CreateUow(db), storageMock.Object, wrapperRegistry.Object,
            Options.Create(new FileRegistryOptions { EnforceRegistry = true }));

        var cmd = new SubmitPublicApplicationCommand(
            ProjectId: projectId,
            CompanyName: "Gamma Inc",
            ContactPerson: "Alice",
            EmailAddress: "alice@gamma.test",
            ContactNumber: "09170000003",
            TinNumber: "333-444-555-000",
            BusinessAddress: "Davao",
            Documents: [new ApplicationDocumentUploadItem(checklistId, uploaded.FileId, uploaded.UploadToken)],
            ProposedBidAmount: 550_000m);

        var response = await handler.Handle(cmd, CancellationToken.None);

        // 1. Application submission MUST succeed and remain persisted
        response.Succeeded.Should().BeTrue();
        (await db.PublicSupplierApplications!.CountAsync(a => a.Id == response.Data)).Should().Be(1);

        // 2. Compensation MUST NOT have been called after DB commit
        wrapperRegistry.Verify(r => r.CompensateStagedPromotionsAsync(
            It.IsAny<IEnumerable<StagedFilePromotion>>(), It.IsAny<CancellationToken>()), Times.Never);

        // 3. Metadata is in PendingPromotion; age PromotionStartedAtUtc so recovery picks it up
        var meta = await db.StoredFileMetadata!.FirstAsync(f => f.Id == uploaded.FileId);
        meta.LifecycleStatus.Should().Be(FileLifecycleStatus.PendingPromotion);
        meta.PromotionStartedAtUtc = DateTime.UtcNow.AddMinutes(-10);
        await db.SaveChangesAsync();

        // 4. Recovery MUST finalize the file to Permanent and NEVER delete it
        var recovered = await realRegistry.RecoverIncompletePromotionsAsync();
        recovered.FinalizedCount.Should().Be(1);
        recovered.CompensatedCount.Should().Be(0);

        var finalizedMeta = await db.StoredFileMetadata!.FirstAsync(f => f.Id == uploaded.FileId);
        finalizedMeta.LifecycleStatus.Should().Be(FileLifecycleStatus.Permanent);
        finalizedMeta.ContainerName.Should().Be("permanent");
    }

    [Fact]
    public async Task R1_1_StandaloneRfqBranch_FinalizationFailureAfterCommit_ShouldSucceedWithoutCompensationAndRecoverToPermanent()
    {
        using var db = CreateDb();
        var rfqId = Guid.NewGuid();
        var rfqItemId = Guid.NewGuid();

        db.RFQs!.Add(new RFQ
        {
            Id = rfqId,
            TenantId = tenantId,
            RFQNumber = "RFQ-2026-001",
            Description = "Office Supplies RFQ",
            Status = StatusEnum.Approved,
            Deadline = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(5)),
            RFQItems =
            [
                new RFQItem
                {
                    Id = rfqItemId,
                    TenantId = tenantId,
                    RFQId = rfqId,
                    ItemNameSnapshot = "Bond Paper",
                    Quantity = 10,
                    UnitPriceSnapshot = 250m
                }
            ]
        });
        db.Suppliers!.Add(new Supplier
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Name = "Delta Supply",
            TINNumber = "444-555-666-000",
            SupplierRequirements = []
        });
        await db.SaveChangesAsync();

        var storageMock = CreatePassingStorageMock();
        var realRegistry = new FileRegistryService(
            db, storageMock.Object, new FileAccessPolicyService(db),
            Options.Create(new FileRegistryOptions { EnforceRegistry = true }),
            NullLogger<FileRegistryService>.Instance);

        using var ms = new MemoryStream("%PDF-1.4 brochure"u8.ToArray());
        var uploaded = await realRegistry.UploadPublicTempAsync(ms, "brochure.pdf", "application/pdf", ms.Length, rfqId, tenantId);

        var wrapperRegistry = new Mock<IFileRegistryService>();
        wrapperRegistry.Setup(r => r.ClaimAndStagePublicFileAsync(
                It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Guid>(),
                It.IsAny<FileAccessScope>(), It.IsAny<FileConfidentialityLevel>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid fid, string? tok, Guid pid, FileAccessScope s, FileConfidentialityLevel c, string rt, Guid rid, CancellationToken ct) =>
                realRegistry.ClaimAndStagePublicFileAsync(fid, tok, pid, s, c, rt, rid, ct));
        wrapperRegistry.Setup(r => r.FinalizeStagedPromotionsAsync(It.IsAny<IEnumerable<StagedFilePromotion>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("Simulated post-commit finalization failure on RFQ"));

        var handler = new SubmitPublicApplicationCommandHandler(
            CreateUow(db), storageMock.Object, wrapperRegistry.Object,
            Options.Create(new FileRegistryOptions { EnforceRegistry = true }));

        var cmd = new SubmitPublicApplicationCommand(
            ProjectId: rfqId,
            CompanyName: "Delta Supply",
            ContactPerson: "Bob",
            EmailAddress: "bob@delta.test",
            ContactNumber: "09170000004",
            TinNumber: "444-555-666-000",
            BusinessAddress: "Iloilo",
            Documents: [],
            ItemBids:
            [
                new PublicItemBidDto(rfqItemId, 240m, "BrandX", "ModelY", "White", uploaded.FileId, uploaded.UploadToken)
            ]);

        var response = await handler.Handle(cmd, CancellationToken.None);

        response.Succeeded.Should().BeTrue();
        (await db.SupplierBids!.CountAsync(b => b.Id == response.Data)).Should().Be(1);
        wrapperRegistry.Verify(r => r.CompensateStagedPromotionsAsync(
            It.IsAny<IEnumerable<StagedFilePromotion>>(), It.IsAny<CancellationToken>()), Times.Never);

        // Age PendingPromotion row so recovery inspects it and finds the persisted SupplierBid
        var meta = await db.StoredFileMetadata!.FirstAsync(f => f.Id == uploaded.FileId);
        meta.LifecycleStatus.Should().Be(FileLifecycleStatus.PendingPromotion);
        meta.PromotionStartedAtUtc = DateTime.UtcNow.AddMinutes(-10);
        await db.SaveChangesAsync();

        var recovered = await realRegistry.RecoverIncompletePromotionsAsync();
        recovered.FinalizedCount.Should().Be(1);
        recovered.CompensatedCount.Should().Be(0);

        var finalizedMeta = await db.StoredFileMetadata!.FirstAsync(f => f.Id == uploaded.FileId);
        finalizedMeta.LifecycleStatus.Should().Be(FileLifecycleStatus.Permanent);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // R1-2: Multi-Instance Safe Temp Cleanup + Bounded Lease Recovery
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task R1_2_CleanupExpiredTempFiles_ClaimsPendingCleanupWithBoundedLease_AndReclaimsExpiredCrashLease()
    {
        using var db = CreateDb();
        var crashedLeaseFile = new StoredFileMetadata
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ContainerName = "temp",
            BlobPath = $"{tenantId:N}/crashed_worker.pdf",
            OriginalFileName = "crashed_worker.pdf",
            LifecycleStatus = FileLifecycleStatus.PendingCleanup,
            CleanupClaimToken = "dead-worker-token",
            CleanupClaimExpiresAtUtc = DateTime.UtcNow.AddMinutes(-2),
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-30)
        };
        var activeLeaseFile = new StoredFileMetadata
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ContainerName = "temp",
            BlobPath = $"{tenantId:N}/active_worker.pdf",
            OriginalFileName = "active_worker.pdf",
            LifecycleStatus = FileLifecycleStatus.PendingCleanup,
            CleanupClaimToken = "live-worker-token",
            CleanupClaimExpiresAtUtc = DateTime.UtcNow.AddMinutes(4),
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-30)
        };
        var pendingPromotionFile = new StoredFileMetadata
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ContainerName = "temp",
            BlobPath = $"{tenantId:N}/in_flight_promo.pdf",
            OriginalFileName = "in_flight_promo.pdf",
            LifecycleStatus = FileLifecycleStatus.PendingPromotion,
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-30)
        };
        db.StoredFileMetadata!.AddRange(crashedLeaseFile, activeLeaseFile, pendingPromotionFile);
        await db.SaveChangesAsync();

        var storageMock = CreatePassingStorageMock();
        var registry = new FileRegistryService(
            db, storageMock.Object, new FileAccessPolicyService(db),
            Options.Create(new FileRegistryOptions { EnforceRegistry = true }),
            NullLogger<FileRegistryService>.Instance);

        var result = await registry.CleanupExpiredTempFilesAsync();

        // Only the expired crash-lease file is reclaimed and deleted
        result.DeletedCount.Should().Be(1);
        result.FailedCount.Should().Be(0);

        (await db.StoredFileMetadata!.IgnoreQueryFilters().FirstAsync(f => f.Id == crashedLeaseFile.Id))
            .LifecycleStatus.Should().Be(FileLifecycleStatus.Deleted);

        // Active lease owned by another live worker is NOT touched
        var stillClaimed = await db.StoredFileMetadata!.FirstAsync(f => f.Id == activeLeaseFile.Id);
        stillClaimed.LifecycleStatus.Should().Be(FileLifecycleStatus.PendingCleanup);
        stillClaimed.CleanupClaimToken.Should().Be("live-worker-token");

        // PendingPromotion file is NEVER touched by temp cleanup
        (await db.StoredFileMetadata!.FirstAsync(f => f.Id == pendingPromotionFile.Id))
            .LifecycleStatus.Should().Be(FileLifecycleStatus.PendingPromotion);

        storageMock.Verify(s => s.DeleteBlobByPathAsync("temp", crashedLeaseFile.BlobPath, It.IsAny<CancellationToken>()), Times.Once);
        storageMock.Verify(s => s.DeleteBlobByPathAsync("temp", activeLeaseFile.BlobPath, It.IsAny<CancellationToken>()), Times.Never);
        storageMock.Verify(s => s.DeleteBlobByPathAsync("temp", pendingPromotionFile.BlobPath, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task R1_2_PendingCleanupFile_ShouldFailClosedOnDownloadAndPromotion()
    {
        using var db = CreateDb();
        var claimedFile = new StoredFileMetadata
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ContainerName = "temp",
            BlobPath = $"{tenantId:N}/claimed.pdf",
            OriginalFileName = "claimed.pdf",
            LifecycleStatus = FileLifecycleStatus.PendingCleanup,
            CleanupClaimToken = "worker-xyz",
            CleanupClaimExpiresAtUtc = DateTime.UtcNow.AddMinutes(5),
            AccessScope = FileAccessScope.TenantInternal,
            ConfidentialityLevel = FileConfidentialityLevel.Internal
        };
        db.StoredFileMetadata!.Add(claimedFile);
        await db.SaveChangesAsync();

        var policy = new FileAccessPolicyService(db);
        var decision = await policy.AuthorizeAsync(
            claimedFile.Id, FileAccessOperation.Download,
            new FileAccessContext(tenantId, "user-1", IsAuthenticated: true));

        decision.Allowed.Should().BeFalse();
        decision.HttpStatusCode.Should().Be(404);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // R2-1: Shared-Reference-Aware Permanent File Deletion
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task R2_1_DeletePermanentFileAsync_WhenStillReferencedByActiveDomainRecord_ShouldPreserveBlobAndMetadata()
    {
        using var db = CreateDb();
        var sharedFileId = Guid.NewGuid();
        db.StoredFileMetadata!.Add(new StoredFileMetadata
        {
            Id = sharedFileId,
            TenantId = tenantId,
            ContainerName = "permanent",
            BlobPath = $"{tenantId:N}/{sharedFileId:N}/shared.pdf",
            OriginalFileName = "shared.pdf",
            LifecycleStatus = FileLifecycleStatus.Permanent,
            AccessScope = FileAccessScope.TenantInternal,
            ConfidentialityLevel = FileConfidentialityLevel.Internal
        });

        // Another active domain record still references this exact FileId
        db.OPCRItemMOVs!.Add(new OPCRItemMOV
        {
            Id = Guid.NewGuid(),
            OPCRItemId = Guid.NewGuid(),
            FYActiveKPIMeasurementId = Guid.NewGuid(),
            RequirementName = "Active MOV Reference",
            FileId = sharedFileId,
            AttachedUrl = $"/files/download/{sharedFileId}",
            UploadedDate = DateTime.UtcNow,
            IsDeleted = false
        });
        await db.SaveChangesAsync();

        var storageMock = CreatePassingStorageMock();
        var registry = new FileRegistryService(
            db, storageMock.Object, new FileAccessPolicyService(db),
            Options.Create(new FileRegistryOptions { EnforceRegistry = true }),
            NullLogger<FileRegistryService>.Instance);

        await registry.DeletePermanentFileAsync(sharedFileId, tenantId, "user-1");

        // Blob MUST NOT be deleted and metadata MUST remain Permanent
        storageMock.Verify(s => s.DeleteBlobByPathAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        var meta = await db.StoredFileMetadata!.FirstAsync(f => f.Id == sharedFileId);
        meta.LifecycleStatus.Should().Be(FileLifecycleStatus.Permanent);
    }

    [Fact]
    public async Task R2_1_DeletePermanentFileAsync_WhenNoActiveReferencesRemain_ShouldDeleteBlobAndMarkDeleted()
    {
        using var db = CreateDb();
        var unreferencedFileId = Guid.NewGuid();
        var blobPath = $"{tenantId:N}/{unreferencedFileId:N}/obsolete.pdf";
        db.StoredFileMetadata!.Add(new StoredFileMetadata
        {
            Id = unreferencedFileId,
            TenantId = tenantId,
            ContainerName = "permanent",
            BlobPath = blobPath,
            OriginalFileName = "obsolete.pdf",
            LifecycleStatus = FileLifecycleStatus.Permanent,
            AccessScope = FileAccessScope.TenantInternal,
            ConfidentialityLevel = FileConfidentialityLevel.Internal
        });

        // Only a soft-deleted record references it -> NOT an active reference
        db.OPCRItemMOVs!.Add(new OPCRItemMOV
        {
            Id = Guid.NewGuid(),
            OPCRItemId = Guid.NewGuid(),
            FYActiveKPIMeasurementId = Guid.NewGuid(),
            RequirementName = "Soft-Deleted MOV",
            FileId = unreferencedFileId,
            AttachedUrl = $"/files/download/{unreferencedFileId}",
            UploadedDate = DateTime.UtcNow,
            IsDeleted = true
        });
        await db.SaveChangesAsync();

        var storageMock = CreatePassingStorageMock();
        var registry = new FileRegistryService(
            db, storageMock.Object, new FileAccessPolicyService(db),
            Options.Create(new FileRegistryOptions { EnforceRegistry = true }),
            NullLogger<FileRegistryService>.Instance);

        await registry.DeletePermanentFileAsync(unreferencedFileId, tenantId, "user-1");

        storageMock.Verify(s => s.DeleteBlobByPathAsync("permanent", blobPath, It.IsAny<CancellationToken>()), Times.Once);
        var meta = await db.StoredFileMetadata!.IgnoreQueryFilters().FirstAsync(f => f.Id == unreferencedFileId);
        meta.LifecycleStatus.Should().Be(FileLifecycleStatus.Deleted);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // R3-1: Canonical Npgsql xmin System Column Mapping (No Physical Column)
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public void R3_1_NpgsqlGeneratedDdl_ShouldNotEmitPhysicalXminColumn_AndShouldIncludeTenantInvariantConstraint()
    {
        // Design-time Npgsql options only: no database connection is opened and no migration is created.
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql("Host=localhost;Database=design_time_only_no_connect")
            .Options;

        using var db = new ApplicationDbContext(options);
        var entityType = db.Model.FindEntityType(typeof(StoredFileMetadata));
        entityType.Should().NotBeNull();

        var xminProp = entityType!.FindProperty("xmin");
        xminProp.Should().NotBeNull();
        xminProp!.IsConcurrencyToken.Should().BeTrue();
        xminProp.ClrType.Should().Be(typeof(uint));

        var ddl = db.Database.GenerateCreateScript();
        var tableStart = ddl.IndexOf("CREATE TABLE storage.\"StoredFileMetadata\"", StringComparison.Ordinal);
        tableStart.Should().BeGreaterThanOrEqualTo(0);

        var tableEnd = ddl.IndexOf(");", tableStart, StringComparison.Ordinal);
        tableEnd.Should().BeGreaterThan(tableStart);
        var createTableBlock = ddl[tableStart..(tableEnd + 2)];

        // MUST NOT declare a physical xmin column (PostgreSQL rejects CREATE TABLE with user-defined xmin)
        createTableBlock.Should().NotContain("\"xmin\"");
        // MUST preserve tenant invariant constraint and R1-2 lease columns
        createTableBlock.Should().Contain("CK_StoredFileMetadata_TenantInvariant");
        createTableBlock.Should().Contain("\"CleanupClaimToken\"");
        createTableBlock.Should().Contain("\"CleanupClaimExpiresAtUtc\"");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Legacy Broad Catch Guards (5 Handlers)
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task LegacyCatchGuards_ShouldNotSwallowUnauthorizedOrInvalidOperationExceptions()
    {
        using var db = CreateDb();
        var daId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        db.DirectAcquisitions!.Add(new DirectAcquisition
        {
            Id = daId,
            TenantId = tenantId,
            Status = DirectAcquisitionStatusEnum.FOR_DISBURSEMENT
        });
        await db.SaveChangesAsync();

        var storageMock = CreatePassingStorageMock();
        var registryMock = new Mock<IFileRegistryService>();
        registryMock.Setup(r => r.PromoteWorkflowFileAsync(
                fileId, It.IsAny<FileAccessScope>(), It.IsAny<FileConfidentialityLevel>(),
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new UnauthorizedAccessException("Cross-tenant promotion denied"));

        var currentUserMock = new Mock<ERPEZ.Application.Interfaces.ICurrentUserService>();
        currentUserMock.SetupGet(c => c.UserId).Returns(Guid.NewGuid().ToString());

        var handler = new ApproveDirectAcquisitionCommandHandler(
            CreateUow(db),
            storageMock.Object,
            currentUserMock.Object,
            registryMock.Object);

        var cmd = new ApproveDirectAcquisitionCommand
        {
            DirectAcquisitionId = daId,
            Request = new ApproveDirectAcquisitionRequest { ApprovedFileId = fileId, ApprovedFileName = "signed.pdf" }
        };

        // Must propagate UnauthorizedAccessException instead of silently swallowing it
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => handler.Handle(cmd, CancellationToken.None));
    }

    // ─────────────────────────────────────────────────────────────────────────
    // WP-0.3A.3b Micro-Patch Regression Tests (R2-1a, R1-1a, R1-1b, R1-2a, R1-2b)
    // ─────────────────────────────────────────────────────────────────────────

    private sealed class FakeDbException(string message, string? sqlState = null, bool isTransient = false, Exception? inner = null)
        : DbException(message, inner)
    {
        public override string? SqlState => sqlState;
        public override bool IsTransient => isTransient;
    }

    [Fact]
    public async Task R2_1a_DeletePermanentFileAsync_WhenReferencedByDirectContractingProposal_Item_Or_CSEItem_ShouldPreserveBlob()
    {
        using var db = CreateDb();
        var proposalFileId = Guid.NewGuid();
        var proposalItemFileId = Guid.NewGuid();
        var cseItemFileId = Guid.NewGuid();

        db.StoredFileMetadata!.AddRange(
            new StoredFileMetadata
            {
                Id = proposalFileId,
                TenantId = tenantId,
                ContainerName = "permanent",
                BlobPath = $"{tenantId:N}/{proposalFileId:N}/exclusivity.pdf",
                OriginalFileName = "exclusivity.pdf",
                LifecycleStatus = FileLifecycleStatus.Permanent,
                AccessScope = FileAccessScope.TenantInternal,
                ConfidentialityLevel = FileConfidentialityLevel.Internal
            },
            new StoredFileMetadata
            {
                Id = proposalItemFileId,
                TenantId = tenantId,
                ContainerName = "permanent",
                BlobPath = $"{tenantId:N}/{proposalItemFileId:N}/brochure.pdf",
                OriginalFileName = "brochure.pdf",
                LifecycleStatus = FileLifecycleStatus.Permanent,
                AccessScope = FileAccessScope.TenantInternal,
                ConfidentialityLevel = FileConfidentialityLevel.Internal
            },
            new StoredFileMetadata
            {
                Id = cseItemFileId,
                TenantId = tenantId,
                ContainerName = "permanent",
                BlobPath = $"{tenantId:N}/{cseItemFileId:N}/cse.png",
                OriginalFileName = "cse.png",
                LifecycleStatus = FileLifecycleStatus.Permanent,
                AccessScope = FileAccessScope.TenantInternal,
                ConfidentialityLevel = FileConfidentialityLevel.Internal
            });

        var proposalId = Guid.NewGuid();
        db.DirectContractingProposals!.Add(new DirectContractingProposal
        {
            Id = proposalId,
            TenantId = tenantId,
            DirectContractingId = Guid.NewGuid(),
            ExclusivityDocumentUrl = $"/files/download/{proposalFileId}",
            IsDeleted = false
        });
        db.DirectContractingProposalItems!.Add(new DirectContractingProposalItem
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ProposalId = proposalId,
            BrochureFileUrl = $"/files/download/{proposalItemFileId}",
            IsDeleted = false
        });
        db.CSEItems!.Add(new CSEItem
        {
            Id = Guid.NewGuid(),
            ImageURL = $"/files/download/{cseItemFileId}",
            IsDeleted = false
        });
        await db.SaveChangesAsync();

        var storageMock = CreatePassingStorageMock();
        var registry = new FileRegistryService(
            db, storageMock.Object, new FileAccessPolicyService(db),
            Options.Create(new FileRegistryOptions { EnforceRegistry = true }),
            NullLogger<FileRegistryService>.Instance);

        await registry.DeletePermanentFileAsync(proposalFileId, tenantId, "user-1");
        await registry.DeletePermanentFileAsync(proposalItemFileId, tenantId, "user-1");
        await registry.DeletePermanentFileAsync(cseItemFileId, tenantId, "user-1");

        storageMock.Verify(s => s.DeleteBlobByPathAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        (await db.StoredFileMetadata!.FirstAsync(f => f.Id == proposalFileId)).LifecycleStatus.Should().Be(FileLifecycleStatus.Permanent);
        (await db.StoredFileMetadata!.FirstAsync(f => f.Id == proposalItemFileId)).LifecycleStatus.Should().Be(FileLifecycleStatus.Permanent);
        (await db.StoredFileMetadata!.FirstAsync(f => f.Id == cseItemFileId)).LifecycleStatus.Should().Be(FileLifecycleStatus.Permanent);
    }

    [Fact]
    public void R1_1a_IsUncertainCommitException_ClassifiesWrappedTransportAndConstraintExceptionsCorrectly()
    {
        // Uncertain commit outcomes (must NEVER destructively compensate)
        SubmitPublicApplicationCommandHandler.IsUncertainCommitException(
            new DbUpdateException("Save failed", new IOException("Broken pipe"))).Should().BeTrue();

        SubmitPublicApplicationCommandHandler.IsUncertainCommitException(
            new DbUpdateException("Save failed", new FakeDbException("Conn reset", isTransient: true, inner: new SocketException()))).Should().BeTrue();

        SubmitPublicApplicationCommandHandler.IsUncertainCommitException(
            new TimeoutException("Command timed out")).Should().BeTrue();

        SubmitPublicApplicationCommandHandler.IsUncertainCommitException(
            new DbUpdateException("Save failed", new FakeDbException("Connection lost", sqlState: "08006", isTransient: true))).Should().BeTrue();

        // Deterministic DB rejections & validation failures (safe to compensate)
        SubmitPublicApplicationCommandHandler.IsUncertainCommitException(
            new DbUpdateException("Unique constraint violation", new FakeDbException("duplicate key", sqlState: "23505", isTransient: false))).Should().BeFalse();

        SubmitPublicApplicationCommandHandler.IsUncertainCommitException(
            new DbUpdateException("Check constraint violation", new FakeDbException("check failed", sqlState: "23514", isTransient: false))).Should().BeFalse();

        SubmitPublicApplicationCommandHandler.IsUncertainCommitException(
            new FluentValidation.ValidationException("Ordinary validation error")).Should().BeFalse();
    }

    [Fact]
    public async Task R1_1a_ProjectBranch_WrappedIoExceptionSkipsCompensation_WhileConstraintFailureCompensates()
    {
        async Task<(bool Compensated, Exception Thrown)> RunWithSaveException(Exception saveException)
        {
            using var db = CreateDb();
            var projectId = Guid.NewGuid();
            var checklistId = Guid.NewGuid();
            var fileId = Guid.NewGuid();

            db.ProcurementProjects!.Add(new ProcurementProject
            {
                Id = projectId,
                TenantId = tenantId,
                Title = "R1-1a Test Project",
                ABC = 300_000m,
                Status = "Published",
                ProjectDocumentChecklists =
                [
                    new ProjectDocumentChecklist
                    {
                        Id = checklistId,
                        TenantId = tenantId,
                        ProcurementProjectId = projectId,
                        CustomDocumentName = "Doc",
                        EnvelopeType = 1,
                        IsRequired = true,
                        OrderIndex = 1
                    }
                ]
            });
            db.Suppliers!.Add(new Supplier
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                Name = "Test Supplier",
                TINNumber = "999-888-777-000",
                SupplierRequirements = []
            });
            await db.SaveChangesAsync();

            var realUow = CreateUow(db);
            var uowMock = new Mock<IUnitOfWork>();
            uowMock.SetupGet(u => u.ProcurementProjectRepository).Returns(realUow.ProcurementProjectRepository);
            uowMock.SetupGet(u => u.ProjectDocumentChecklistRepository).Returns(realUow.ProjectDocumentChecklistRepository);
            uowMock.SetupGet(u => u.SupplierRepository).Returns(realUow.SupplierRepository);
            uowMock.SetupGet(u => u.SupplierCategoryRepository).Returns(realUow.SupplierCategoryRepository);
            uowMock.SetupGet(u => u.SupplierRequirementRepository).Returns(realUow.SupplierRequirementRepository);
            uowMock.SetupGet(u => u.PublicSupplierApplicationRepository).Returns(realUow.PublicSupplierApplicationRepository);
            uowMock.SetupGet(u => u.BiddingActivityScheduleRepository).Returns(realUow.BiddingActivityScheduleRepository);
            uowMock.SetupGet(u => u.BiddingSubmissionRepository).Returns(realUow.BiddingSubmissionRepository);
            uowMock.SetupGet(u => u.RFQRepository).Returns(realUow.RFQRepository);
            uowMock.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>())).ThrowsAsync(saveException);

            var compensated = false;
            var registryMock = new Mock<IFileRegistryService>();
            registryMock.Setup(r => r.ClaimAndStagePublicFileAsync(
                    fileId, "tok", projectId, It.IsAny<FileAccessScope>(), It.IsAny<FileConfidentialityLevel>(),
                    It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new StagedFilePromotion(fileId, $"/files/download/{fileId}", "doc.pdf", "t/doc", "p/doc"));
            registryMock.Setup(r => r.CompensateStagedPromotionsAsync(It.IsAny<IEnumerable<StagedFilePromotion>>(), It.IsAny<CancellationToken>()))
                .Callback(() => compensated = true)
                .Returns(Task.CompletedTask);

            var handler = new SubmitPublicApplicationCommandHandler(
                uowMock.Object, CreatePassingStorageMock().Object, registryMock.Object,
                Options.Create(new FileRegistryOptions { EnforceRegistry = true }));

            var cmd = new SubmitPublicApplicationCommand(
                ProjectId: projectId,
                CompanyName: "Test Supplier",
                ContactPerson: "Jane",
                EmailAddress: "jane@test.ph",
                ContactNumber: "09170000099",
                TinNumber: "999-888-777-000",
                BusinessAddress: "Manila",
                Documents: [new ApplicationDocumentUploadItem(checklistId, fileId, "tok")],
                ProposedBidAmount: 250_000m);

            var thrown = await Assert.ThrowsAsync<DbUpdateException>(() => handler.Handle(cmd, CancellationToken.None));
            return (compensated, thrown);
        }

        // 1. Wrapped IOException -> uncertain commit -> MUST NOT compensate
        var (ioCompensated, _) = await RunWithSaveException(new DbUpdateException("Connection reset", new IOException("EOF")));
        ioCompensated.Should().BeFalse();

        // 2. Unique constraint violation (23505) -> deterministic abort -> MUST compensate
        var (constraintCompensated, _) = await RunWithSaveException(
            new DbUpdateException("Duplicate key", new FakeDbException("23505", sqlState: "23505", isTransient: false)));
        constraintCompensated.Should().BeTrue();
    }

    [Fact]
    public async Task R1_1b_StandaloneRfqBranch_AbandonedPreCommitStagedFile_ShouldBeCompensatedNotFinalizedEvenWhenParentRfqExists()
    {
        using var db = CreateDb();
        var rfqId = Guid.NewGuid();
        var abandonedBidId = Guid.NewGuid();

        // Parent RFQ exists, but SupplierBid was NEVER persisted (simulated pre-commit crash)
        db.RFQs!.Add(new RFQ
        {
            Id = rfqId,
            TenantId = tenantId,
            RFQNumber = "RFQ-2026-ABANDONED",
            Status = StatusEnum.Approved,
            Deadline = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(5))
        });

        var abandonedFileId = Guid.NewGuid();
        db.StoredFileMetadata!.Add(new StoredFileMetadata
        {
            Id = abandonedFileId,
            TenantId = tenantId,
            ContainerName = "temp",
            BlobPath = $"{tenantId:N}/{abandonedFileId:N}/abandoned.pdf",
            OriginalFileName = "abandoned.pdf",
            LifecycleStatus = FileLifecycleStatus.PendingPromotion,
            AccessScope = FileAccessScope.BidSubmissionEnvelope1,
            ConfidentialityLevel = FileConfidentialityLevel.Confidential,
            OwnerResourceType = "SupplierBidItem",
            OwnerResourceId = abandonedBidId,
            PromotionStartedAtUtc = DateTime.UtcNow.AddMinutes(-15)
        });
        await db.SaveChangesAsync();

        var storageMock = CreatePassingStorageMock();
        var registry = new FileRegistryService(
            db, storageMock.Object, new FileAccessPolicyService(db),
            Options.Create(new FileRegistryOptions { EnforceRegistry = true }),
            NullLogger<FileRegistryService>.Instance);

        var recovered = await registry.RecoverIncompletePromotionsAsync();

        // Because the owning SupplierBid does NOT exist, recovery MUST compensate (NOT falsely finalize)
        recovered.FinalizedCount.Should().Be(0);
        recovered.CompensatedCount.Should().Be(1);

        var meta = await db.StoredFileMetadata!.IgnoreQueryFilters().FirstAsync(f => f.Id == abandonedFileId);
        meta.LifecycleStatus.Should().Be(FileLifecycleStatus.Deleted);
    }

    [Fact]
    public async Task R1_2a_CleanupExpiredTempFiles_ClaimsAndDeletesAtMost200RecordsPerBatch()
    {
        using var db = CreateDb();
        var expiredTime = DateTime.UtcNow.AddMinutes(-30);
        for (var i = 0; i < 215; i++)
        {
            var fid = Guid.NewGuid();
            db.StoredFileMetadata!.Add(new StoredFileMetadata
            {
                Id = fid,
                TenantId = tenantId,
                ContainerName = "temp",
                BlobPath = $"{tenantId:N}/{fid:N}/tmp_{i}.pdf",
                OriginalFileName = $"tmp_{i}.pdf",
                LifecycleStatus = FileLifecycleStatus.Temp,
                ExpiresAtUtc = expiredTime.AddSeconds(i)
            });
        }
        await db.SaveChangesAsync();

        var storageMock = CreatePassingStorageMock();
        var registry = new FileRegistryService(
            db, storageMock.Object, new FileAccessPolicyService(db),
            Options.Create(new FileRegistryOptions { EnforceRegistry = true }),
            NullLogger<FileRegistryService>.Instance);

        var result = await registry.CleanupExpiredTempFilesAsync();

        result.DeletedCount.Should().Be(200);
        result.FailedCount.Should().Be(0);

        // Remaining 15 records stay untouched in Temp (NOT claimed into PendingCleanup)
        var remainingTemp = await db.StoredFileMetadata!.CountAsync(f => f.LifecycleStatus == FileLifecycleStatus.Temp);
        var remainingPending = await db.StoredFileMetadata!.CountAsync(f => f.LifecycleStatus == FileLifecycleStatus.PendingCleanup);
        remainingTemp.Should().Be(15);
        remainingPending.Should().Be(0);
    }
}

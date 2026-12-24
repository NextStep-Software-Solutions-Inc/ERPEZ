using System.Security.Claims;
using ERPEZ.Application.Features.Planning.OPCRItemMOV.Commands.UpdateOPCRItemMOV;
using ERPEZ.Application.Features.Planning.OPCRItemMOV.Dtos;
using ERPEZ.Application.Features.Procurement.MasterDocumentType.Commands.CreateMasterDocumentType;
using ERPEZ.Application.Features.Procurement.NoticeOfAwards.Commands.ApproveNoticeOfAward;
using ERPEZ.Application.Features.Procurement.NoticeOfAwards.Dtos;
using ERPEZ.Application.Features.Procurement.ProjectDocumentChecklist.Commands.AddCustomRequirement;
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
using ERPEZ.Shared.Interfaces;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace Dashboard.Application.UnitTests.Storage;

/// <summary>
/// WP-0.3A.2 verification tests:
/// - Workflow promotion via IFileRegistryService.PromoteWorkflowFileAsync (server-derived TenantId + sub).
/// - GlobalTemplate promotion sets TenantId = null and AccessScope = GlobalTemplate (MasterDocumentType).
/// - PublicNotice promotion binds OwnerResourceId = ProcurementProjectId (AddCustomRequirement).
/// - Safe permanent file replacement promotes NEW file before deleting OLD file (UpdateOPCRItemMOV).
/// - Shared permanent file reference promotion is idempotent (no duplicate StoredFileMetadata rows).
/// - Signed-document workflows (NOA approval) promote temp signed file via IFileRegistryService.
/// - Cross-tenant workflow promotion & deletion fail closed.
/// </summary>
public class Wp03A2WorkflowMigrationTests
{
    private readonly Guid tenantA = Guid.NewGuid();
    private readonly Guid tenantB = Guid.NewGuid();

    private static ApplicationDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static FileRegistryService CreateRegistry(
        ApplicationDbContext db,
        Guid activeTenantId,
        string actorSub,
        Mock<IFileStorageService>? storageMock = null,
        bool enforceRegistry = true,
        bool containersPrivate = true)
    {
        storageMock ??= new Mock<IFileStorageService>();
        storageMock.Setup(s => s.UploadTempToPathAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        storageMock.Setup(s => s.CopyTempToPermanentAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        storageMock.Setup(s => s.DeleteBlobByPathAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var tenantMock = new Mock<ITenantContextService>();
        tenantMock.Setup(t => t.TenantId).Returns(activeTenantId);

        var httpCtx = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", actorSub)], "TestAuth"))
        };
        var privacyMock = new Mock<IStoragePrivacyGuard>();
        privacyMock.Setup(g => g.EnsureContainersPrivateAsync(It.IsAny<CancellationToken>())).ReturnsAsync(containersPrivate);

        return new FileRegistryService(
            db,
            storageMock.Object,
            new FileAccessPolicyService(db),
            Options.Create(new FileRegistryOptions { EnforceRegistry = enforceRegistry }),
            NullLogger<FileRegistryService>.Instance,
            tenantMock.Object,
            new HttpContextAccessor { HttpContext = httpCtx },
            privacyMock.Object);
    }

    [Fact]
    public async Task PromoteWorkflowFileAsync_GlobalTemplate_SetsTenantIdNullAndGlobalTemplateScope()
    {
        using var db = CreateDb();
        var registry = CreateRegistry(db, tenantA, "admin-1");
        using var ms = new MemoryStream("%PDF-1.4 template"u8.ToArray());
        var temp = await registry.UploadAuthenticatedTempAsync(ms, "bid_form.pdf", "application/pdf", ms.Length, tenantA, "admin-1");

        var uowMock = new Mock<IUnitOfWork>();
        uowMock.Setup(u => u.MasterDocumentTypeRepository.IsNameDuplicateAsync(It.IsAny<string>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        uowMock.Setup(u => u.MasterDocumentTypeRepository.AddAsync(It.IsAny<MasterDocumentType>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        uowMock.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var handler = new CreateMasterDocumentTypeCommandHandler(uowMock.Object, Mock.Of<IFileStorageService>(), registry);
        var res = await handler.Handle(new CreateMasterDocumentTypeCommand
        {
            Name = "Financial Form",
            Description = "Desc",
            EnvelopeType = 2,
            FileId = temp.Id
        }, CancellationToken.None);

        res.Succeeded.Should().BeTrue();
        var meta = await db.StoredFileMetadata!.FirstAsync(f => f.Id == temp.Id);
        meta.LifecycleStatus.Should().Be(FileLifecycleStatus.Permanent);
        meta.AccessScope.Should().Be(FileAccessScope.GlobalTemplate);
        meta.ConfidentialityLevel.Should().Be(FileConfidentialityLevel.Public);
        meta.TenantId.Should().BeNull("global templates must have TenantId = null");
    }

    [Fact]
    public async Task PromoteWorkflowFileAsync_CustomChecklistRequirement_BindsPublicNoticeToProject()
    {
        using var db = CreateDb();
        var registry = CreateRegistry(db, tenantA, "bac-sec-1");
        using var ms = new MemoryStream("%PDF-1.4 notice"u8.ToArray());
        var temp = await registry.UploadAuthenticatedTempAsync(ms, "specs.pdf", "application/pdf", ms.Length, tenantA, "bac-sec-1");

        var projectId = Guid.NewGuid();
        var uowMock = new Mock<IUnitOfWork>();
        uowMock.Setup(u => u.ProcurementProjectRepository.GetByIdAsync(projectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcurementProject { Id = projectId, TenantId = tenantA, Status = "Draft" });
        uowMock.Setup(u => u.ProjectDocumentChecklistRepository.AddAsync(It.IsAny<ProjectDocumentChecklist>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        uowMock.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var handler = new AddCustomRequirementCommandHandler(uowMock.Object, Mock.Of<IFileStorageService>(), registry);
        var res = await handler.Handle(new AddCustomRequirementCommand
        {
            ProcurementProjectId = projectId,
            CustomDocumentName = "Custom Spec",
            EnvelopeType = 1,
            OrderIndex = 1,
            FileId = temp.Id
        }, CancellationToken.None);

        res.Succeeded.Should().BeTrue();
        var meta = await db.StoredFileMetadata!.FirstAsync(f => f.Id == temp.Id);
        meta.LifecycleStatus.Should().Be(FileLifecycleStatus.Permanent);
        meta.AccessScope.Should().Be(FileAccessScope.PublicNotice);
        meta.OwnerResourceType.Should().Be("ProcurementProject");
        meta.OwnerResourceId.Should().Be(projectId);
        meta.TenantId.Should().Be(tenantA);
    }

    [Fact]
    public async Task UpdateOPCRItemMOV_SafeReplacement_PromotesNewFileBeforeDeletingOldAndPreservesOldOnFailure()
    {
        using var db = CreateDb();
        var oldFileId = Guid.NewGuid();
        db.StoredFileMetadata!.Add(new StoredFileMetadata
        {
            Id = oldFileId,
            TenantId = tenantA,
            ContainerName = "permanent",
            BlobPath = $"{tenantA:N}/{oldFileId:N}/old.pdf",
            OriginalFileName = "old.pdf",
            LifecycleStatus = FileLifecycleStatus.Permanent
        });
        await db.SaveChangesAsync();

        var registry = CreateRegistry(db, tenantA, "user-1");
        var movId = Guid.NewGuid();
        var mov = new OPCRItemMOV { Id = movId, OPCRItemId = Guid.NewGuid(), FYActiveKPIMeasurementId = Guid.NewGuid(), RequirementName = "MOV", FileId = oldFileId };

        var uowMock = new Mock<IUnitOfWork>();
        uowMock.Setup(u => u.OPCRItemMOVRepository.GetByIdAsync(movId, It.IsAny<CancellationToken>())).ReturnsAsync(mov);
        uowMock.Setup(u => u.OPCRItemMOVRepository.FindAsync(It.IsAny<System.Linq.Expressions.Expression<Func<OPCRItemMOV, bool>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((OPCRItemMOV?)null);

        var handler = new UpdateOPCRItemMOVCommandHandler(uowMock.Object, Mock.Of<IFileStorageService>(), registry);

        // Attempt replacement with an unknown/invalid FileId -> MUST throw AND keep oldFileId intact!
        var badAct = () => handler.Handle(new UpdateOPCRItemMOVCommand { Id = movId, Request = new UpdateOPCRItemMOVRequest { FileId = Guid.NewGuid() } }, CancellationToken.None);
        await badAct.Should().ThrowAsync<UnauthorizedAccessException>();
        (await db.StoredFileMetadata!.FirstAsync(f => f.Id == oldFileId)).LifecycleStatus.Should().Be(FileLifecycleStatus.Permanent);

        // Now upload valid new file and replace -> promotes new file AND soft-deletes old file
        using var ms = new MemoryStream("%PDF-1.4 new"u8.ToArray());
        var newTemp = await registry.UploadAuthenticatedTempAsync(ms, "new.pdf", "application/pdf", ms.Length, tenantA, "user-1");

        var ok = await handler.Handle(new UpdateOPCRItemMOVCommand { Id = movId, Request = new UpdateOPCRItemMOVRequest { FileId = newTemp.Id } }, CancellationToken.None);
        ok.Succeeded.Should().BeTrue();
        (await db.StoredFileMetadata!.FirstAsync(f => f.Id == newTemp.Id)).LifecycleStatus.Should().Be(FileLifecycleStatus.Permanent);
        (await db.StoredFileMetadata!.IgnoreQueryFilters().FirstAsync(f => f.Id == oldFileId)).LifecycleStatus.Should().Be(FileLifecycleStatus.Deleted);
    }

    [Fact]
    public async Task SharedPermanentReference_IsIdempotent_AndCrossTenantPromotionOrDeletionFailsClosed()
    {
        using var db = CreateDb();
        var registryA = CreateRegistry(db, tenantA, "user-a");
        using var ms = new MemoryStream("%PDF-1.4 shared"u8.ToArray());
        var temp = await registryA.UploadAuthenticatedTempAsync(ms, "approval.pdf", "application/pdf", ms.Length, tenantA, "user-a");

        // Promote once for ProcurementProject, then promote same fileId for ApprovalEvent -> idempotent, 1 row total
        var first = await registryA.PromoteWorkflowFileAsync(temp.Id, FileAccessScope.TenantInternal, FileConfidentialityLevel.Internal, "ProcurementProject", Guid.NewGuid());
        var second = await registryA.PromoteWorkflowFileAsync(temp.Id, FileAccessScope.TenantInternal, FileConfidentialityLevel.Internal, "ProcurementProjectApprovalEvent", Guid.NewGuid());
        first.Url.Should().Be(second.Url);
        (await db.StoredFileMetadata!.CountAsync(f => f.Id == temp.Id)).Should().Be(1);

        // Cross-tenant promotion or deletion by tenantB fails closed
        var registryB = CreateRegistry(db, tenantB, "user-b");
        await FluentActions.Invoking(() => registryB.PromoteWorkflowFileAsync(temp.Id, FileAccessScope.TenantInternal, FileConfidentialityLevel.Internal, "Other", Guid.NewGuid()))
            .Should().ThrowAsync<UnauthorizedAccessException>();
        await FluentActions.Invoking(() => registryB.DeleteWorkflowPermanentFileAsync(temp.Id))
            .Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact]
    public async Task ApproveNoticeOfAward_PromotesSignedDocumentThroughRegistry()
    {
        using var db = CreateDb();
        var registry = CreateRegistry(db, tenantA, "hope-1");
        using var ms = new MemoryStream("%PDF-1.4 signed noa"u8.ToArray());
        var temp = await registry.UploadAuthenticatedTempAsync(ms, "NOA-signed.pdf", "application/pdf", ms.Length, tenantA, "hope-1");

        var noaId = Guid.NewGuid();
        var noa = new NoticeOfAward { Id = noaId, TenantId = tenantA, Status = NoticeOfAwardStatus.ForApproval, ProcurementProjectId = Guid.NewGuid() };
        var uowMock = new Mock<IUnitOfWork>();
        uowMock.Setup(u => u.NoticeOfAwardRepository.FindAsync(It.IsAny<System.Linq.Expressions.Expression<Func<NoticeOfAward, bool>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(noa);
        uowMock.Setup(u => u.ProcurementProjectRepository.FindAsync(It.IsAny<System.Linq.Expressions.Expression<Func<ProcurementProject, bool>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcurementProject?)null);
        uowMock.Setup(u => u.NoticeOfAwardActivityRepository.AddAsync(It.IsAny<NoticeOfAwardActivity>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        uowMock.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var handler = new ApproveNoticeOfAwardCommandHandler(uowMock.Object, registry);
        var res = await handler.Handle(
            new ApproveNoticeOfAwardCommand(noaId, new ApproveNoticeOfAwardRequest(temp.Id, "NOA-signed.pdf", null, null, "Approved"), Guid.NewGuid(), "HoPE"),
            CancellationToken.None);

        res.Succeeded.Should().BeTrue();
        var meta = await db.StoredFileMetadata!.FirstAsync(f => f.Id == temp.Id);
        meta.LifecycleStatus.Should().Be(FileLifecycleStatus.Permanent);
        meta.ConfidentialityLevel.Should().Be(FileConfidentialityLevel.Confidential);
        meta.OwnerResourceType.Should().Be("NoticeOfAward");
        meta.OwnerResourceId.Should().Be(noaId);
    }
}

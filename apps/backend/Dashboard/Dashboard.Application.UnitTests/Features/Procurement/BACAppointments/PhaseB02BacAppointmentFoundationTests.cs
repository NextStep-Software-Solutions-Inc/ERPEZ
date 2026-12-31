using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Api.Controllers;
using ERPEZ.Application.Common.Exceptions;
using ERPEZ.Application.Features.Procurement.BACAppointments.Commands.ActivateBACAppointment;
using ERPEZ.Application.Features.Procurement.BACAppointments.Commands.AssignBACAppointmentProject;
using ERPEZ.Application.Features.Procurement.BACAppointments.Commands.CreateBACAppointment;
using ERPEZ.Application.Features.Procurement.BACAppointments.Commands.LinkBACAppointmentUser;
using ERPEZ.Application.Features.Procurement.BACAppointments.Commands.RevokeBACAppointment;
using ERPEZ.Application.Features.Procurement.BACAppointments.Commands.SupersedeBACAppointment;
using ERPEZ.Application.Features.Procurement.BACAppointments.Commands.UnlinkBACAppointmentUser;
using ERPEZ.Application.Features.Procurement.BACAppointments.Dtos;
using ERPEZ.Application.Features.Procurement.BACAppointments.Queries.GetBACAppointmentHistory;
using ERPEZ.Application.Features.Procurement.BACAppointments.Queries.GetBACAppointments;
using ERPEZ.Application.Features.Procurement.BACCommittees.Commands.CreateBACCommittee;
using ERPEZ.Application.Features.Procurement.BACCommittees.Queries.GetBACCommittees;
using ERPEZ.Application.Interfaces;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Application.Options;
using ERPEZ.Application.Services;
using ERPEZ.Domain.Entities.Planning;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Entities.Storage;
using ERPEZ.Domain.Enums;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Infrastructure.Persistence;
using ERPEZ.Infrastructure.Services;
using ERPEZ.Shared.Authorization;
using ERPEZ.Shared.Constants;
using ERPEZ.Shared.Exceptions;
using ERPEZ.Shared.Interfaces;
using ERPEZ.Shared.Middlewares;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Sieve.Services;
using Xunit;

namespace Dashboard.Application.UnitTests.Features.Procurement.BACAppointments;

/// <summary>
/// Phase B0.2 — BAC/TWG Appointment Foundation Automated Tests (Clean Architecture / MediatR CQRS).
/// </summary>
public class PhaseB02BacAppointmentFoundationTests
{
    private readonly Guid tenantA = ApplicationDbContext.DefaultTestTenantId;
    private readonly Guid tenantB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    private static ApplicationDbContext CreateDb(string? dbName = null, Guid? tenantId = null)
    {
        var opts = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(dbName ?? Guid.NewGuid().ToString())
            .Options;

        if (tenantId.HasValue)
        {
            var ctx = new Mock<ITenantRequestContext>();
            ctx.SetupGet(t => t.IsResolved).Returns(true);
            ctx.SetupGet(t => t.TenantId).Returns(tenantId.Value);
            return new ApplicationDbContext(opts, ctx.Object);
        }

        return new ApplicationDbContext(opts);
    }

    private static UnitOfWork CreateUow(ApplicationDbContext db)
    {
        var sp = new Mock<IServiceProvider>();
        sp.Setup(s => s.GetService(typeof(ISieveProcessor))).Returns(Mock.Of<ISieveProcessor>());
        return new UnitOfWork(db, sp.Object);
    }

    private static ITenantContextService CreateTenantCtx(Guid tid)
    {
        var mock = new Mock<ITenantContextService>();
        mock.SetupGet(t => t.IsResolved).Returns(true);
        mock.SetupGet(t => t.TenantId).Returns(tid);
        return mock.Object;
    }

    // ── 1. Multiple Committees Per Tenant & Extensible Classification ────────

    [Fact]
    public async Task MultipleCommitteesPerTenant_AreSupportedWithExtensibleClassification()
    {
        using var db = CreateDb();
        var uow = CreateUow(db);
        var tenantCtx = CreateTenantCtx(tenantA);
        var createHandler = new CreateBACCommitteeCommandHandler(uow, tenantCtx, NullLogger<CreateBACCommitteeCommandHandler>.Instance);
        var listHandler = new GetBACCommitteesQueryHandler(uow, tenantCtx);

        (await createHandler.Handle(new CreateBACCommitteeCommand("Primary Goods BAC", "BAC-GOODS", BACCommitteeType.BAC, "Goods & Services BAC", null, "admin"), CancellationToken.None)).Succeeded.Should().BeTrue();
        (await createHandler.Handle(new CreateBACCommitteeCommand("Infrastructure BAC", "BAC-INFRA", BACCommitteeType.BAC, "Civil Works BAC", null, "admin"), CancellationToken.None)).Succeeded.Should().BeTrue();
        (await createHandler.Handle(new CreateBACCommitteeCommand("IT Technical Working Group", "TWG-IT", BACCommitteeType.TWG, "ICT Evaluation TWG", null, "admin"), CancellationToken.None)).Succeeded.Should().BeTrue();
        (await createHandler.Handle(new CreateBACCommitteeCommand("BAC Secretariat", "BAC-SEC", BACCommitteeType.Secretariat, null, null, "admin"), CancellationToken.None)).Succeeded.Should().BeTrue();

        var listRes = await listHandler.Handle(new GetBACCommitteesQuery(), CancellationToken.None);
        listRes.Succeeded.Should().BeTrue();
        listRes.Data.Should().HaveCount(4);
    }

    // ── 2, 3, 4, 5: Nullable UserId, Unlinked Appointee, Link/Unlink, User Deactivation ──

    [Fact]
    public async Task AppointmentWithoutErpAccount_LinkUnlink_AndUserDeactivation_PreserveOfficialIdentityAndHistory()
    {
        using var db = CreateDb();
        var committeeId = Guid.NewGuid();
        var officeId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var todayUtc = DateOnly.FromDateTime(DateTime.UtcNow);

        db.Offices!.Add(new Office { Id = officeId, TenantId = tenantA, Name = "Admin Office", Code = "ADM" });
        db.BACCommittees!.Add(new BACCommittee { Id = committeeId, TenantId = tenantA, Name = "Main BAC", Code = "BAC-1", CommitteeType = BACCommitteeType.BAC });
        db.Users!.Add(new User { Id = userId, OfficeId = officeId, Username = "jdelacruz", Email = "j@agency.gov.ph", FirstName = "Juan", LastName = "Dela Cruz", IsActive = true });
        await db.SaveChangesAsync();

        var uow = CreateUow(db);
        var tenantCtx = CreateTenantCtx(tenantA);
        var verifier = new BacAppointmentVerifier(db, NullLogger<BacAppointmentVerifier>.Instance);

        var createHandler = new CreateBACAppointmentCommandHandler(uow, tenantCtx, NullLogger<CreateBACAppointmentCommandHandler>.Instance);
        var activateHandler = new ActivateBACAppointmentCommandHandler(uow, tenantCtx, NullLogger<ActivateBACAppointmentCommandHandler>.Instance);
        var linkHandler = new LinkBACAppointmentUserCommandHandler(uow, tenantCtx, NullLogger<LinkBACAppointmentUserCommandHandler>.Instance);
        var unlinkHandler = new UnlinkBACAppointmentUserCommandHandler(uow, tenantCtx, NullLogger<UnlinkBACAppointmentUserCommandHandler>.Instance);

        // 1. Create official appointment WITHOUT an ERP UserId (nullable UserId)
        var createRes = await createHandler.Handle(new CreateBACAppointmentCommand(
            new CreateBACAppointmentRequest(
                committeeId, "Engr. Maria Clara Santos", "Chief Administrative Officer", "Admin Division",
                BACAppointmentRole.Chairperson, null, BACAppointmentScope.CommitteeStanding,
                "SO-2026-001", todayUtc.AddDays(-5), "University President (HoPE)",
                todayUtc.AddDays(-1), todayUtc.AddDays(180),
                SupportingDocumentFileId: null, UserId: null),
            "admin"), CancellationToken.None);

        var createdDto = createRes.Data!;
        createdDto.UserId.Should().BeNull();
        createdDto.OfficialName.Should().Be("Engr. Maria Clara Santos");
        createdDto.Status.Should().Be("Draft");

        await activateHandler.Handle(new ActivateBACAppointmentCommand(createdDto.Id, "admin"), CancellationToken.None);

        // 2. Link ERP user account -> official identity MUST remain unchanged
        var linkRes = await linkHandler.Handle(new LinkBACAppointmentUserCommand(createdDto.Id, userId, "admin"), CancellationToken.None);
        linkRes.Data!.UserId.Should().Be(userId);
        linkRes.Data.OfficialName.Should().Be("Engr. Maria Clara Santos");
        linkRes.Data.AppointmentOrderNumber.Should().Be("SO-2026-001");

        // Verifier succeeds while ERP user is active
        var verOk = await verifier.VerifyAsync(new BacAppointmentVerificationRequest(userId, tenantA, todayUtc));
        verOk.IsVerified.Should().BeTrue();
        verOk.OfficialName.Should().Be("Engr. Maria Clara Santos");

        // 3. Deactivate ERP user -> verifier denies authenticated action, BUT appointment record stays intact
        var user = await db.Users!.FirstAsync(u => u.Id == userId);
        user.IsActive = false;
        await db.SaveChangesAsync();

        (await verifier.VerifyAsync(new BacAppointmentVerificationRequest(userId, tenantA, todayUtc)))
            .IsVerified.Should().BeFalse();

        var persistedAppt = await db.BACAppointments!.FirstAsync(a => a.Id == createdDto.Id);
        persistedAppt.IsDeleted.Should().BeFalse();
        persistedAppt.Status.Should().Be(BACAppointmentStatus.Active);
        persistedAppt.OfficialName.Should().Be("Engr. Maria Clara Santos");

        // 4. Unlink ERP user -> official identity & appointment history remain preserved
        var unlinkRes = await unlinkHandler.Handle(new UnlinkBACAppointmentUserCommand(createdDto.Id, "admin"), CancellationToken.None);
        unlinkRes.Data!.UserId.Should().BeNull();
        unlinkRes.Data.OfficialName.Should().Be("Engr. Maria Clara Santos");
    }

    // ── 6 & 7: Effective-Date Validation, Supersession Chain & Revocation ────

    [Fact]
    public async Task EffectiveDateValidation_SupersessionChain_AndRevocation_PreserveFullHistory()
    {
        using var db = CreateDb();
        var committeeId = Guid.NewGuid();
        var officeId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var todayUtc = DateOnly.FromDateTime(DateTime.UtcNow);

        db.Offices!.Add(new Office { Id = officeId, TenantId = tenantA, Name = "Finance Office", Code = "FIN" });
        db.BACCommittees!.Add(new BACCommittee { Id = committeeId, TenantId = tenantA, Name = "Main BAC", Code = "BAC-MAIN", CommitteeType = BACCommitteeType.BAC });
        db.Users!.Add(new User { Id = userId, OfficeId = officeId, Username = "member1", Email = "m1@agency.gov.ph", FirstName = "Ana", LastName = "Reyes", IsActive = true });
        await db.SaveChangesAsync();

        var uow = CreateUow(db);
        var tenantCtx = CreateTenantCtx(tenantA);
        var verifier = new BacAppointmentVerifier(db, NullLogger<BacAppointmentVerifier>.Instance);

        var createHandler = new CreateBACAppointmentCommandHandler(uow, tenantCtx, NullLogger<CreateBACAppointmentCommandHandler>.Instance);
        var activateHandler = new ActivateBACAppointmentCommandHandler(uow, tenantCtx, NullLogger<ActivateBACAppointmentCommandHandler>.Instance);
        var supersedeHandler = new SupersedeBACAppointmentCommandHandler(uow, tenantCtx, NullLogger<SupersedeBACAppointmentCommandHandler>.Instance);
        var revokeHandler = new RevokeBACAppointmentCommandHandler(uow, tenantCtx, NullLogger<RevokeBACAppointmentCommandHandler>.Instance);
        var historyHandler = new GetBACAppointmentHistoryQueryHandler(uow, tenantCtx);

        // Invalid effective dates (EffectiveTo < EffectiveFrom) -> ValidationException
        await Assert.ThrowsAsync<ValidationException>(() => createHandler.Handle(new CreateBACAppointmentCommand(
            new CreateBACAppointmentRequest(
                committeeId, "Ana Reyes", "Member", "Finance",
                BACAppointmentRole.RegularMember, null, BACAppointmentScope.CommitteeStanding,
                "SO-BAD", todayUtc, "HoPE",
                todayUtc.AddDays(10), todayUtc.AddDays(5)),
            "admin"), CancellationToken.None));

        // Create & activate Term 1 appointment
        var term1Id = (await createHandler.Handle(new CreateBACAppointmentCommand(
            new CreateBACAppointmentRequest(
                committeeId, "Ana Reyes", "Member", "Finance",
                BACAppointmentRole.RegularMember, null, BACAppointmentScope.CommitteeStanding,
                "SO-2025-010", todayUtc.AddDays(-5), "HoPE",
                todayUtc, todayUtc.AddDays(30), UserId: userId),
            "admin"), CancellationToken.None)).Data!.Id;
        await activateHandler.Handle(new ActivateBACAppointmentCommand(term1Id, "admin"), CancellationToken.None);

        // Expired date check -> verifier denies after EffectiveTo
        (await verifier.VerifyAsync(new BacAppointmentVerificationRequest(userId, tenantA, todayUtc.AddDays(60))))
            .IsVerified.Should().BeFalse();

        // Supersede Term 1 with Term 2
        var term2Id = (await supersedeHandler.Handle(new SupersedeBACAppointmentCommand(
            term1Id,
            new SupersedeBACAppointmentRequest(
                "Ana Reyes", "Vice Chair", "Finance",
                BACAppointmentRole.ViceChairperson, null, BACAppointmentScope.CommitteeStanding,
                "SO-2026-011", todayUtc, "HoPE",
                todayUtc, todayUtc.AddDays(365),
                Reason: "Annual reconstitution order", UserId: userId, ActivateImmediately: true),
            "admin"), CancellationToken.None)).Data!.Id;

        // Verify full history chain contains BOTH Term 1 (Replaced) and Term 2 (Active)
        var chain = (await historyHandler.Handle(new GetBACAppointmentHistoryQuery(term2Id), CancellationToken.None)).Data!;
        chain.Should().HaveCount(2);
        chain[0].Id.Should().Be(term1Id);
        chain[0].Status.Should().Be("Replaced");
        chain[1].Id.Should().Be(term2Id);
        chain[1].Status.Should().Be("Active");
        chain[1].SupersedesAppointmentId.Should().Be(term1Id);

        (await verifier.VerifyAsync(new BacAppointmentVerificationRequest(userId, tenantA, todayUtc.AddDays(60))))
            .IsVerified.Should().BeTrue();

        // Revoke Term 2 -> verifier immediately denies
        await revokeHandler.Handle(new RevokeBACAppointmentCommand(term2Id, "SO-REV-2026-01", "Reassigned to regional office", "admin"), CancellationToken.None);
        (await verifier.VerifyAsync(new BacAppointmentVerificationRequest(userId, tenantA, todayUtc.AddDays(60))))
            .IsVerified.Should().BeFalse();
    }

    // ── 8, 9, 10: Multiple Project Assignments, Wrong-Tenant & Wrong-Project Rejection ──

    [Fact]
    public async Task ProjectAssignments_OneAppointmentCoversMultipleProjects_AndRejectsWrongProjectOrWrongTenant()
    {
        using var db = CreateDb();
        var committeeId = Guid.NewGuid();
        var officeId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var project1Id = Guid.NewGuid();
        var project2Id = Guid.NewGuid();
        var project3UnassignedId = Guid.NewGuid();
        var otherTenantProjectId = Guid.NewGuid();
        var todayUtc = DateOnly.FromDateTime(DateTime.UtcNow);

        db.Offices!.Add(new Office { Id = officeId, TenantId = tenantA, Name = "ICT Office", Code = "ICT" });
        db.BACCommittees!.Add(new BACCommittee { Id = committeeId, TenantId = tenantA, Name = "TWG Pool", Code = "TWG-1", CommitteeType = BACCommitteeType.TWG });
        db.Users!.Add(new User { Id = userId, OfficeId = officeId, Username = "twg_eng", Email = "twg@agency.gov.ph", FirstName = "Leo", LastName = "Cruz", IsActive = true });
        db.ProcurementProjects!.AddRange(
            new ProcurementProject { Id = project1Id, TenantId = tenantA, Title = "Project 1", Status = "Active" },
            new ProcurementProject { Id = project2Id, TenantId = tenantA, Title = "Project 2", Status = "Active" },
            new ProcurementProject { Id = project3UnassignedId, TenantId = tenantA, Title = "Project 3", Status = "Active" },
            new ProcurementProject { Id = otherTenantProjectId, TenantId = tenantB, Title = "Tenant B Project", Status = "Active" });
        await db.SaveChangesAsync();

        var uow = CreateUow(db);
        var tenantCtx = CreateTenantCtx(tenantA);
        var verifier = new BacAppointmentVerifier(db, NullLogger<BacAppointmentVerifier>.Instance);

        var createHandler = new CreateBACAppointmentCommandHandler(uow, tenantCtx, NullLogger<CreateBACAppointmentCommandHandler>.Instance);
        var activateHandler = new ActivateBACAppointmentCommandHandler(uow, tenantCtx, NullLogger<ActivateBACAppointmentCommandHandler>.Instance);
        var assignHandler = new AssignBACAppointmentProjectCommandHandler(uow, tenantCtx, NullLogger<AssignBACAppointmentProjectCommandHandler>.Instance);

        var apptId = (await createHandler.Handle(new CreateBACAppointmentCommand(
            new CreateBACAppointmentRequest(
                committeeId, "Engr. Leo Cruz", "IT Specialist", "ICT Unit",
                BACAppointmentRole.TWGMember, null, BACAppointmentScope.ProjectSpecific,
                "SO-TWG-2026-01", todayUtc, "HoPE",
                todayUtc, todayUtc.AddDays(365), UserId: userId),
            "admin"), CancellationToken.None)).Data!.Id;
        await activateHandler.Handle(new ActivateBACAppointmentCommand(apptId, "admin"), CancellationToken.None);

        // Assign the single appointment to Project 1 and Project 2
        (await assignHandler.Handle(new AssignBACAppointmentProjectCommand(apptId, project1Id, todayUtc, todayUtc.AddDays(365), null, "admin"), CancellationToken.None)).Succeeded.Should().BeTrue();
        (await assignHandler.Handle(new AssignBACAppointmentProjectCommand(apptId, project2Id, todayUtc, todayUtc.AddDays(365), null, "admin"), CancellationToken.None)).Succeeded.Should().BeTrue();

        // Cross-tenant project assignment MUST be rejected (NotFoundException)
        await Assert.ThrowsAsync<NotFoundException>(() =>
            assignHandler.Handle(new AssignBACAppointmentProjectCommand(apptId, otherTenantProjectId, todayUtc, null, null, "admin"), CancellationToken.None));

        // Verifier allows Project 1 & 2, denies unassigned Project 3 & wrong tenant B
        (await verifier.VerifyAsync(new BacAppointmentVerificationRequest(userId, tenantA, todayUtc.AddDays(10), ProcurementProjectId: project1Id))).IsVerified.Should().BeTrue();
        (await verifier.VerifyAsync(new BacAppointmentVerificationRequest(userId, tenantA, todayUtc.AddDays(10), ProcurementProjectId: project2Id))).IsVerified.Should().BeTrue();
        (await verifier.VerifyAsync(new BacAppointmentVerificationRequest(userId, tenantA, todayUtc.AddDays(10), ProcurementProjectId: project3UnassignedId))).IsVerified.Should().BeFalse();
        (await verifier.VerifyAsync(new BacAppointmentVerificationRequest(userId, tenantB, todayUtc.AddDays(10), ProcurementProjectId: project1Id))).IsVerified.Should().BeFalse();
    }

    // ── 11, 12, 13: Clean Architecture Thin Controllers, Permissions, Composite Tenant FKs & Shadow xmin ──

    [Fact]
    public void EfModel_AndThinControllers_EnforceCleanArchitecture_TenantSafeFKs_ShadowXmin_AndPermissions()
    {
        using var db = CreateDb();

        foreach (var entityType in new[] { typeof(BACCommittee), typeof(BACAppointment), typeof(BACProjectAssignment) })
        {
            entityType.GetProperty("xmin").Should().BeNull();
            var efType = db.Model.FindEntityType(entityType)!;
            var xmin = efType.FindProperty("xmin");
            xmin.Should().NotBeNull();
            xmin!.ClrType.Should().Be(typeof(uint));
            xmin.IsConcurrencyToken.Should().BeTrue();
        }

        // Composite tenant-safe FKs
        var apptType = db.Model.FindEntityType(typeof(BACAppointment))!;
        apptType.GetForeignKeys().Should().Contain(fk =>
            fk.PrincipalEntityType.ClrType == typeof(BACCommittee) &&
            fk.Properties.Select(p => p.Name).SequenceEqual(new[] { "BACCommitteeId", "TenantId" }));
        apptType.GetForeignKeys().Should().Contain(fk =>
            fk.PrincipalEntityType.ClrType == typeof(User) &&
            fk.DeleteBehavior == DeleteBehavior.SetNull);

        var assignType = db.Model.FindEntityType(typeof(BACProjectAssignment))!;
        assignType.GetForeignKeys().Should().Contain(fk =>
            fk.PrincipalEntityType.ClrType == typeof(BACAppointment) &&
            fk.Properties.Select(p => p.Name).SequenceEqual(new[] { "BACAppointmentId", "TenantId" }));
        assignType.GetForeignKeys().Should().Contain(fk =>
            fk.PrincipalEntityType.ClrType == typeof(ProcurementProject) &&
            fk.Properties.Select(p => p.Name).SequenceEqual(new[] { "ProcurementProjectId", "TenantId" }));

        // Clean Architecture: both controllers MUST depend ONLY on MediatR ISender (+ optional ICurrentUserService), NEVER IUnitOfWork or DbContext
        foreach (var ctrlType in new[] { typeof(BACCommitteesController), typeof(BACAppointmentsController) })
        {
            ctrlType.GetCustomAttributes<AuthorizeAttribute>().Should().NotBeEmpty();
            var ctorParams = ctrlType.GetConstructors().Single().GetParameters().Select(p => p.ParameterType).ToList();
            ctorParams.Should().NotContain(typeof(IUnitOfWork));
            ctorParams.Should().NotContain(typeof(ApplicationDbContext));
        }

        typeof(BACAppointmentsController).GetMethod(nameof(BACAppointmentsController.Create))!
            .GetCustomAttributes<HasPermissionAttribute>()
            .Should().Contain(a => a.Policy == Permissions.Procurement.bacManage);
    }

    // ── 14: Supporting Document Centralized File Registry Authorization ──────

    [Fact]
    public async Task CreateAppointment_WithSupportingDocument_PromotesViaFileRegistry_AndDeniesUnauthorizedFile()
    {
        using var db = CreateDb();
        var committeeId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        db.BACCommittees!.Add(new BACCommittee { Id = committeeId, TenantId = tenantA, Name = "Main BAC", Code = "BAC-DOC", CommitteeType = BACCommitteeType.BAC });
        await db.SaveChangesAsync();

        var registryMock = new Mock<IFileRegistryService>();
        registryMock
            .Setup(r => r.StageWorkflowFileAsync(
                fileId, FileAccessScope.TenantInternal, FileConfidentialityLevel.Internal, "BACAppointment", It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ForbiddenException("Cross-tenant file denied."));

        var handler = new CreateBACAppointmentCommandHandler(
            CreateUow(db), CreateTenantCtx(tenantA), NullLogger<CreateBACAppointmentCommandHandler>.Instance, registryMock.Object);

        await Assert.ThrowsAsync<ForbiddenException>(() => handler.Handle(new CreateBACAppointmentCommand(
            new CreateBACAppointmentRequest(
                committeeId, "Dr. Jose Rizal", "Chair", "Office of VP",
                BACAppointmentRole.Chairperson, null, BACAppointmentScope.CommitteeStanding,
                "SO-DOC-01", new DateOnly(2026, 1, 1), "HoPE",
                new DateOnly(2026, 1, 1), null, SupportingDocumentFileId: fileId),
            "admin"), CancellationToken.None));

        (await db.BACAppointments!.CountAsync()).Should().Be(0);
    }

    // ── 15: Legacy BACMembers Document-Generation Compatibility ──────────────

    [Fact]
    public async Task LegacyBACMembers_RemainIntact_AndDocumentSignatoryResolutionContinuesWorking()
    {
        using var db = CreateDb();
        db.BACMembers!.Add(new BACMember
        {
            Id = Guid.NewGuid(),
            TenantId = tenantA,
            FullName = "Legacy BAC Chair",
            Position = "VP for Administration",
            Role = "Chairperson",
            Order = 1,
            IsActive = true
        });
        await db.SaveChangesAsync();

        var ctxService = new RFQDocumentContextService(
            CreateUow(db),
            new ConfigurationBuilder().Build(),
            NullLogger<RFQDocumentContextService>.Instance);

        var resolved = await ctxService.ResolveAsync("RFQ-COMPAT-01", Guid.NewGuid(), Guid.Empty, CancellationToken.None);
        resolved.BacChairpersonName.Should().Be("Legacy BAC Chair");
        resolved.BacChairpersonTitle.Should().Be("VP for Administration");
    }

    // ── B0.2b Regression 1: Cross-Tenant and Unverified User Rejection (B0.2-H1) ──

    [Fact]
    public async Task B02b_H1_CrossTenantAndUnverifiedUsers_AreRejectedInCreateLinkAndSupersede_WhileTenantPositionUserSucceeds()
    {
        var dbName = Guid.NewGuid().ToString();
        using var db = CreateDb(dbName, tenantA);
        var committeeId = Guid.NewGuid();
        var officeAId = Guid.NewGuid();
        var officeBId = Guid.NewGuid();
        var validOfficeUserId = Guid.NewGuid();
        var validPositionUserId = Guid.NewGuid();
        var crossTenantUserId = Guid.NewGuid();
        var unverifiedUserId = Guid.NewGuid();
        var todayUtc = DateOnly.FromDateTime(DateTime.UtcNow);

        db.Offices!.AddRange(
            new Office { Id = officeAId, TenantId = tenantA, Name = "Tenant A Office", Code = "OFF-A" },
            new Office { Id = officeBId, TenantId = tenantB, Name = "Tenant B Office", Code = "OFF-B" });
        db.BACCommittees!.Add(new BACCommittee { Id = committeeId, TenantId = tenantA, Name = "Main BAC", Code = "BAC-H1", CommitteeType = BACCommitteeType.BAC });
        db.Users!.AddRange(
            new User { Id = validOfficeUserId, OfficeId = officeAId, Username = "userA", Email = "a@a.gov.ph", FirstName = "A", LastName = "User", IsActive = true },
            new User { Id = validPositionUserId, OfficeId = null, Username = "posA", Email = "pos@a.gov.ph", FirstName = "Pos", LastName = "User", IsActive = true },
            new User { Id = crossTenantUserId, OfficeId = officeBId, Username = "userB", Email = "b@b.gov.ph", FirstName = "B", LastName = "User", IsActive = true },
            new User { Id = unverifiedUserId, OfficeId = null, Username = "unverified", Email = "u@x.gov.ph", FirstName = "U", LastName = "User", IsActive = true });
        db.PersonnelPositions!.Add(new PersonnelPosition
        {
            Id = Guid.NewGuid(),
            TenantId = tenantA,
            UserId = validPositionUserId,
            PositionId = Guid.NewGuid(),
            IsActive = true,
            StartDate = DateTime.UtcNow.AddDays(-10)
        });
        await db.SaveChangesAsync();

        var uow = CreateUow(db);
        var tenantCtx = CreateTenantCtx(tenantA);
        var createHandler = new CreateBACAppointmentCommandHandler(uow, tenantCtx, NullLogger<CreateBACAppointmentCommandHandler>.Instance);
        var linkHandler = new LinkBACAppointmentUserCommandHandler(uow, tenantCtx, NullLogger<LinkBACAppointmentUserCommandHandler>.Instance);
        var supersedeHandler = new SupersedeBACAppointmentCommandHandler(uow, tenantCtx, NullLogger<SupersedeBACAppointmentCommandHandler>.Instance);

        // Create rejects cross-tenant user and unverified user
        await Assert.ThrowsAsync<ForbiddenException>(() => createHandler.Handle(new CreateBACAppointmentCommand(
            new CreateBACAppointmentRequest(committeeId, "Cross Tenant", "Member", "Unit", BACAppointmentRole.RegularMember, null,
                BACAppointmentScope.CommitteeStanding, "SO-CT-1", todayUtc, "HoPE", todayUtc, todayUtc.AddDays(90), UserId: crossTenantUserId),
            "admin"), CancellationToken.None));

        await Assert.ThrowsAsync<ForbiddenException>(() => createHandler.Handle(new CreateBACAppointmentCommand(
            new CreateBACAppointmentRequest(committeeId, "Unverified", "Member", "Unit", BACAppointmentRole.RegularMember, null,
                BACAppointmentScope.CommitteeStanding, "SO-UV-1", todayUtc, "HoPE", todayUtc, todayUtc.AddDays(90), UserId: unverifiedUserId),
            "admin"), CancellationToken.None));

        // Create succeeds for user verified via active Tenant A PersonnelPosition
        var createdId = (await createHandler.Handle(new CreateBACAppointmentCommand(
            new CreateBACAppointmentRequest(committeeId, "Valid Pos User", "Member", "Unit", BACAppointmentRole.RegularMember, null,
                BACAppointmentScope.CommitteeStanding, "SO-OK-1", todayUtc, "HoPE", todayUtc, todayUtc.AddDays(90), UserId: validPositionUserId),
            "admin"), CancellationToken.None)).Data!.Id;

        // LinkUser rejects cross-tenant and unverified users
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            linkHandler.Handle(new LinkBACAppointmentUserCommand(createdId, crossTenantUserId, "admin"), CancellationToken.None));
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            linkHandler.Handle(new LinkBACAppointmentUserCommand(createdId, unverifiedUserId, "admin"), CancellationToken.None));

        // Supersede rejects cross-tenant and unverified users
        await Assert.ThrowsAsync<ForbiddenException>(() => supersedeHandler.Handle(new SupersedeBACAppointmentCommand(
            createdId,
            new SupersedeBACAppointmentRequest("Replacement", "Member", "Unit", BACAppointmentRole.RegularMember, null,
                BACAppointmentScope.CommitteeStanding, "SO-SUP-1", todayUtc, "HoPE", todayUtc, todayUtc.AddDays(90), "Reconstituted", UserId: crossTenantUserId),
            "admin"), CancellationToken.None));
        await Assert.ThrowsAsync<ForbiddenException>(() => supersedeHandler.Handle(new SupersedeBACAppointmentCommand(
            createdId,
            new SupersedeBACAppointmentRequest("Replacement", "Member", "Unit", BACAppointmentRole.RegularMember, null,
                BACAppointmentScope.CommitteeStanding, "SO-SUP-2", todayUtc, "HoPE", todayUtc, todayUtc.AddDays(90), "Reconstituted", UserId: unverifiedUserId),
            "admin"), CancellationToken.None));
    }

    // ── B0.2b Regression 2: Unauthorized Supporting Document -> 403 Forbidden (B0.2-H2) ──

    [Fact]
    public async Task B02b_H2_UnauthorizedSupportingDocument_ThrowsForbidden403_AndLeavesNoOrphanedAppointment()
    {
        using var db = CreateDb();
        var committeeId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var todayUtc = DateOnly.FromDateTime(DateTime.UtcNow);
        db.BACCommittees!.Add(new BACCommittee { Id = committeeId, TenantId = tenantA, Name = "Main BAC", Code = "BAC-H2", CommitteeType = BACCommitteeType.BAC });
        await db.SaveChangesAsync();

        var registryMock = new Mock<IFileRegistryService>();
        registryMock
            .Setup(r => r.StageWorkflowFileAsync(
                fileId, FileAccessScope.TenantInternal, FileConfidentialityLevel.Internal, "BACAppointment", It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new UnauthorizedAccessException("Cross-tenant file promotion denied."));

        var uow = CreateUow(db);
        var tenantCtx = CreateTenantCtx(tenantA);
        var createHandler = new CreateBACAppointmentCommandHandler(uow, tenantCtx, NullLogger<CreateBACAppointmentCommandHandler>.Instance, registryMock.Object);
        var supersedeHandler = new SupersedeBACAppointmentCommandHandler(uow, tenantCtx, NullLogger<SupersedeBACAppointmentCommandHandler>.Instance, registryMock.Object);

        // Create translates UnauthorizedAccessException -> ForbiddenException and leaves 0 appointments
        var createEx = await Assert.ThrowsAsync<ForbiddenException>(() => createHandler.Handle(new CreateBACAppointmentCommand(
            new CreateBACAppointmentRequest(committeeId, "Dr. Jose Rizal", "Chair", "VP", BACAppointmentRole.Chairperson, null,
                BACAppointmentScope.CommitteeStanding, "SO-H2-1", todayUtc, "HoPE", todayUtc, todayUtc.AddDays(90), SupportingDocumentFileId: fileId),
            "admin"), CancellationToken.None));

        (await db.BACAppointments!.CountAsync()).Should().Be(0);

        // Verify GlobalExceptionHandler maps ForbiddenException -> HTTP 403
        var httpContext = new DefaultHttpContext();
        httpContext.Response.Body = new System.IO.MemoryStream();
        var exceptionHandler = new GlobalExceptionHandler();
        (await exceptionHandler.TryHandleAsync(httpContext, createEx, CancellationToken.None)).Should().BeTrue();
        httpContext.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);

        // Supersede translates UnauthorizedAccessException -> ForbiddenException and preserves prior appointment
        var priorId = (await createHandler.Handle(new CreateBACAppointmentCommand(
            new CreateBACAppointmentRequest(committeeId, "Prior Chair", "Chair", "VP", BACAppointmentRole.Chairperson, null,
                BACAppointmentScope.CommitteeStanding, "SO-H2-PRIOR", todayUtc, "HoPE", todayUtc, todayUtc.AddDays(90)),
            "admin"), CancellationToken.None)).Data!.Id;

        await Assert.ThrowsAsync<ForbiddenException>(() => supersedeHandler.Handle(new SupersedeBACAppointmentCommand(
            priorId,
            new SupersedeBACAppointmentRequest("New Chair", "Chair", "VP", BACAppointmentRole.Chairperson, null,
                BACAppointmentScope.CommitteeStanding, "SO-H2-NEW", todayUtc, "HoPE", todayUtc, todayUtc.AddDays(180),
                "Replaced", SupportingDocumentFileId: fileId),
            "admin"), CancellationToken.None));

        (await db.BACAppointments!.CountAsync()).Should().Be(1);
        (await db.BACAppointments!.FirstAsync(a => a.Id == priorId)).Status.Should().Be(BACAppointmentStatus.Draft);
    }

    // ── B0.2b Regression 3: Failed DB Persistence Never Promotes Permanent File (B0.2-H2) ──

    [Fact]
    public async Task B02b_H2_FailedDbPersistence_NeverInvokesFilePromotion_PreventingOrphanedPermanentFiles()
    {
        var committeeId = Guid.NewGuid();
        var priorId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var todayUtc = DateOnly.FromDateTime(DateTime.UtcNow);
        var committee = new BACCommittee { Id = committeeId, TenantId = tenantA, Name = "Main BAC", Code = "BAC-TX", CommitteeType = BACCommitteeType.BAC, IsActive = true };
        var prior = new BACAppointment { Id = priorId, TenantId = tenantA, BACCommitteeId = committeeId, Committee = committee, OfficialName = "Old", AppointmentOrderNumber = "SO-1", AppointingAuthority = "HoPE", EffectiveFrom = todayUtc, Status = BACAppointmentStatus.Active };

        var committeeRepoMock = new Mock<IBACCommitteeRepository>();
        committeeRepoMock.Setup(r => r.GetByIdAsync(committeeId, It.IsAny<CancellationToken>())).ReturnsAsync(committee);

        var apptRepoMock = new Mock<IBACAppointmentRepository>();
        apptRepoMock.Setup(r => r.GetWithDetailsAsync(priorId, It.IsAny<CancellationToken>())).ReturnsAsync(prior);

        var uowMock = new Mock<IUnitOfWork>();
        uowMock.SetupGet(u => u.BACCommitteeRepository).Returns(committeeRepoMock.Object);
        uowMock.SetupGet(u => u.BACAppointmentRepository).Returns(apptRepoMock.Object);
        uowMock.Setup(u => u.ExecuteInTransactionAsync(It.IsAny<Func<Task>>(), It.IsAny<CancellationToken>()))
            .Returns((Func<Task> op, CancellationToken _) => op());
        uowMock.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ConcurrencyConflictException("Simulated concurrent modification"));

        var registryMock = new Mock<IFileRegistryService>();
        registryMock
            .Setup(r => r.StageWorkflowFileAsync(
                fileId, FileAccessScope.TenantInternal, FileConfidentialityLevel.Internal, "BACAppointment", It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StagedFilePromotion(fileId, $"/files/download/{fileId}", "order.pdf", "temp/order.pdf", "perm/order.pdf"));
        var tenantCtx = CreateTenantCtx(tenantA);

        var createHandler = new CreateBACAppointmentCommandHandler(uowMock.Object, tenantCtx, NullLogger<CreateBACAppointmentCommandHandler>.Instance, registryMock.Object);
        var supersedeHandler = new SupersedeBACAppointmentCommandHandler(uowMock.Object, tenantCtx, NullLogger<SupersedeBACAppointmentCommandHandler>.Instance, registryMock.Object);

        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => createHandler.Handle(new CreateBACAppointmentCommand(
            new CreateBACAppointmentRequest(committeeId, "New Chair", "Chair", "VP", BACAppointmentRole.Chairperson, null,
                BACAppointmentScope.CommitteeStanding, "SO-FAIL-1", todayUtc, "HoPE", todayUtc, todayUtc.AddDays(90), SupportingDocumentFileId: fileId),
            "admin"), CancellationToken.None));

        var concurrencyEx = await Assert.ThrowsAsync<ConcurrencyConflictException>(() => supersedeHandler.Handle(new SupersedeBACAppointmentCommand(
            priorId,
            new SupersedeBACAppointmentRequest("New Chair", "Chair", "VP", BACAppointmentRole.Chairperson, null,
                BACAppointmentScope.CommitteeStanding, "SO-FAIL-2", todayUtc, "HoPE", todayUtc, todayUtc.AddDays(90), "Concurrent supersede", SupportingDocumentFileId: fileId),
            "admin"), CancellationToken.None));

        // Finalize must NEVER run on failed DB persistence; compensation MUST run for both deterministic failures
        registryMock.Verify(
            r => r.FinalizeStagedPromotionsAsync(It.IsAny<IEnumerable<StagedFilePromotion>>(), It.IsAny<CancellationToken>()),
            Times.Never);
        registryMock.Verify(
            r => r.CompensateStagedPromotionsAsync(It.IsAny<IEnumerable<StagedFilePromotion>>(), It.IsAny<CancellationToken>()),
            Times.Exactly(2));

        // Verify GlobalExceptionHandler maps ConcurrencyConflictException -> HTTP 409 Conflict
        var httpContext = new DefaultHttpContext();
        httpContext.Response.Body = new System.IO.MemoryStream();
        var exceptionHandler = new GlobalExceptionHandler();
        (await exceptionHandler.TryHandleAsync(httpContext, concurrencyEx, CancellationToken.None)).Should().BeTrue();
        httpContext.Response.StatusCode.Should().Be(StatusCodes.Status409Conflict);
    }

    // ── B0.2b Regression 4 & 5: Lifecycle Immutability & Inactive/Deleted Committee Rejection (B0.2-M1) ──

    [Fact]
    public async Task B02b_M1_InactiveCommittee_AndInvalidLifecycleTransitions_AreRejected()
    {
        using var db = CreateDb();
        var activeCommitteeId = Guid.NewGuid();
        var inactiveCommitteeId = Guid.NewGuid();
        var officeId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var todayUtc = DateOnly.FromDateTime(DateTime.UtcNow);

        db.Offices!.Add(new Office { Id = officeId, TenantId = tenantA, Name = "Main Office", Code = "MO" });
        db.Users!.Add(new User { Id = userId, OfficeId = officeId, Username = "bac1", Email = "bac1@a.gov.ph", FirstName = "B", LastName = "One", IsActive = true });
        db.BACCommittees!.AddRange(
            new BACCommittee { Id = activeCommitteeId, TenantId = tenantA, Name = "Active BAC", Code = "BAC-ACT", CommitteeType = BACCommitteeType.BAC, IsActive = true },
            new BACCommittee { Id = inactiveCommitteeId, TenantId = tenantA, Name = "Inactive BAC", Code = "BAC-INACT", CommitteeType = BACCommitteeType.BAC, IsActive = false });
        await db.SaveChangesAsync();

        var uow = CreateUow(db);
        var tenantCtx = CreateTenantCtx(tenantA);
        var createHandler = new CreateBACAppointmentCommandHandler(uow, tenantCtx, NullLogger<CreateBACAppointmentCommandHandler>.Instance);
        var activateHandler = new ActivateBACAppointmentCommandHandler(uow, tenantCtx, NullLogger<ActivateBACAppointmentCommandHandler>.Instance);
        var unlinkHandler = new UnlinkBACAppointmentUserCommandHandler(uow, tenantCtx, NullLogger<UnlinkBACAppointmentUserCommandHandler>.Instance);
        var revokeHandler = new RevokeBACAppointmentCommandHandler(uow, tenantCtx, NullLogger<RevokeBACAppointmentCommandHandler>.Instance);
        var supersedeHandler = new SupersedeBACAppointmentCommandHandler(uow, tenantCtx, NullLogger<SupersedeBACAppointmentCommandHandler>.Instance);

        // Creating under inactive committee -> ValidationException
        await Assert.ThrowsAsync<ValidationException>(() => createHandler.Handle(new CreateBACAppointmentCommand(
            new CreateBACAppointmentRequest(inactiveCommitteeId, "Member", "Pos", "Unit", BACAppointmentRole.RegularMember, null,
                BACAppointmentScope.CommitteeStanding, "SO-INACT-1", todayUtc, "HoPE", todayUtc, todayUtc.AddDays(90)),
            "admin"), CancellationToken.None));

        // Create Draft under active committee, then deactivate committee -> Activate fails
        var draftId = (await createHandler.Handle(new CreateBACAppointmentCommand(
            new CreateBACAppointmentRequest(activeCommitteeId, "Member", "Pos", "Unit", BACAppointmentRole.RegularMember, null,
                BACAppointmentScope.CommitteeStanding, "SO-ACT-1", todayUtc, "HoPE", todayUtc, todayUtc.AddDays(90), UserId: userId),
            "admin"), CancellationToken.None)).Data!.Id;

        var committee = await db.BACCommittees!.FirstAsync(c => c.Id == activeCommitteeId);
        committee.IsActive = false;
        await db.SaveChangesAsync();

        await Assert.ThrowsAsync<ValidationException>(() =>
            activateHandler.Handle(new ActivateBACAppointmentCommand(draftId, "admin"), CancellationToken.None));

        // Re-activate committee, activate appointment, then revoke it
        committee.IsActive = true;
        await db.SaveChangesAsync();
        await activateHandler.Handle(new ActivateBACAppointmentCommand(draftId, "admin"), CancellationToken.None);

        // Activating an already Active appointment fails
        await Assert.ThrowsAsync<ValidationException>(() =>
            activateHandler.Handle(new ActivateBACAppointmentCommand(draftId, "admin"), CancellationToken.None));

        await revokeHandler.Handle(new RevokeBACAppointmentCommand(draftId, "SO-REV-1", "Term ended", "admin"), CancellationToken.None);

        // Closed historical appointment cannot be revoked again, superseded, or unlinked
        await Assert.ThrowsAsync<ValidationException>(() =>
            revokeHandler.Handle(new RevokeBACAppointmentCommand(draftId, "SO-REV-2", "Duplicate", "admin"), CancellationToken.None));
        await Assert.ThrowsAsync<ValidationException>(() =>
            unlinkHandler.Handle(new UnlinkBACAppointmentUserCommand(draftId, "admin"), CancellationToken.None));
        await Assert.ThrowsAsync<ValidationException>(() => supersedeHandler.Handle(new SupersedeBACAppointmentCommand(
            draftId,
            new SupersedeBACAppointmentRequest("New", "Pos", "Unit", BACAppointmentRole.RegularMember, null,
                BACAppointmentScope.CommitteeStanding, "SO-SUP-CLOSED", todayUtc, "HoPE", todayUtc, todayUtc.AddDays(90), "Should fail"),
            "admin"), CancellationToken.None));
    }

    // ── B0.2b Regression 6 & 7: Project Assignment Guards, Expiration Consistency & Schema Constraints (B0.2-M1, B0.2-M2) ──

    [Fact]
    public async Task B02b_M1_M2_ProjectAssignmentGuards_DateExpiredBehavior_AndSchemaConstraints_AreEnforced()
    {
        using var db = CreateDb();
        var committeeId = Guid.NewGuid();
        var officeId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var todayUtc = DateOnly.FromDateTime(DateTime.UtcNow);

        db.Offices!.Add(new Office { Id = officeId, TenantId = tenantA, Name = "Main Office", Code = "MO2" });
        db.Users!.Add(new User { Id = userId, OfficeId = officeId, Username = "bac2", Email = "bac2@a.gov.ph", FirstName = "B", LastName = "Two", IsActive = true });
        db.BACCommittees!.Add(new BACCommittee { Id = committeeId, TenantId = tenantA, Name = "Main BAC", Code = "BAC-M2", CommitteeType = BACCommitteeType.BAC, IsActive = true });
        db.ProcurementProjects!.Add(new ProcurementProject { Id = projectId, TenantId = tenantA, Title = "Project X", Status = "Active" });
        await db.SaveChangesAsync();

        var uow = CreateUow(db);
        var tenantCtx = CreateTenantCtx(tenantA);
        var createHandler = new CreateBACAppointmentCommandHandler(uow, tenantCtx, NullLogger<CreateBACAppointmentCommandHandler>.Instance);
        var activateHandler = new ActivateBACAppointmentCommandHandler(uow, tenantCtx, NullLogger<ActivateBACAppointmentCommandHandler>.Instance);
        var linkHandler = new LinkBACAppointmentUserCommandHandler(uow, tenantCtx, NullLogger<LinkBACAppointmentUserCommandHandler>.Instance);
        var assignHandler = new AssignBACAppointmentProjectCommandHandler(uow, tenantCtx, NullLogger<AssignBACAppointmentProjectCommandHandler>.Instance);
        var listHandler = new GetBACAppointmentsQueryHandler(uow, tenantCtx);
        var revokeHandler = new RevokeBACAppointmentCommandHandler(uow, tenantCtx, NullLogger<RevokeBACAppointmentCommandHandler>.Instance);

        // Active current appointment
        var activeId = (await createHandler.Handle(new CreateBACAppointmentCommand(
            new CreateBACAppointmentRequest(committeeId, "Current Member", "Pos", "Unit", BACAppointmentRole.RegularMember, null,
                BACAppointmentScope.ProjectSpecific, "SO-CUR-1", todayUtc, "HoPE", todayUtc, todayUtc.AddDays(60)),
            "admin"), CancellationToken.None)).Data!.Id;
        await activateHandler.Handle(new ActivateBACAppointmentCommand(activeId, "admin"), CancellationToken.None);

        // Date-expired Active appointment (EffectiveTo in the past)
        var expiredId = (await createHandler.Handle(new CreateBACAppointmentCommand(
            new CreateBACAppointmentRequest(committeeId, "Expired Member", "Pos", "Unit", BACAppointmentRole.RegularMember, null,
                BACAppointmentScope.ProjectSpecific, "SO-EXP-1", todayUtc.AddDays(-120), "HoPE", todayUtc.AddDays(-90), todayUtc.AddDays(-10)),
            "admin"), CancellationToken.None)).Data!.Id;
        await activateHandler.Handle(new ActivateBACAppointmentCommand(expiredId, "admin"), CancellationToken.None);

        // Expired query returns date-expired Active appointment; Active query excludes it
        var expiredResults = (await listHandler.Handle(new GetBACAppointmentsQuery(Status: BACAppointmentStatus.Expired), CancellationToken.None)).Data!;
        expiredResults.Select(x => x.Id).Should().ContainSingle().Which.Should().Be(expiredId);

        var activeResults = (await listHandler.Handle(new GetBACAppointmentsQuery(Status: BACAppointmentStatus.Active), CancellationToken.None)).Data!;
        activeResults.Select(x => x.Id).Should().ContainSingle().Which.Should().Be(activeId);

        // Linking user or assigning project to date-expired appointment is rejected
        await Assert.ThrowsAsync<ValidationException>(() =>
            linkHandler.Handle(new LinkBACAppointmentUserCommand(expiredId, userId, "admin"), CancellationToken.None));
        await Assert.ThrowsAsync<ValidationException>(() =>
            assignHandler.Handle(new AssignBACAppointmentProjectCommand(expiredId, projectId, todayUtc, null, null, "admin"), CancellationToken.None));

        // Duplicate active project assignment on current appointment -> ConflictException
        (await assignHandler.Handle(new AssignBACAppointmentProjectCommand(activeId, projectId, todayUtc, todayUtc.AddDays(30), null, "admin"), CancellationToken.None)).Succeeded.Should().BeTrue();
        await Assert.ThrowsAsync<ConflictException>(() =>
            assignHandler.Handle(new AssignBACAppointmentProjectCommand(activeId, projectId, todayUtc, todayUtc.AddDays(30), null, "admin"), CancellationToken.None));

        // Assigning project to a revoked appointment -> ValidationException
        await revokeHandler.Handle(new RevokeBACAppointmentCommand(activeId, "SO-REV-X", "Revoked", "admin"), CancellationToken.None);
        await Assert.ThrowsAsync<ValidationException>(() =>
            assignHandler.Handle(new AssignBACAppointmentProjectCommand(activeId, projectId, todayUtc, null, null, "admin"), CancellationToken.None));

        // EF model schema constraints: CK_BACAppointments_NoSelfSupersession & UX_BACProjectAssignments_Tenant_Appointment_Project_Active
        var designModel = db.GetService<IDesignTimeModel>().Model;
        var apptType = designModel.FindEntityType(typeof(BACAppointment))!;
        apptType.GetCheckConstraints().Should().Contain(c => c.Name == "CK_BACAppointments_NoSelfSupersession");

        var assignType = designModel.FindEntityType(typeof(BACProjectAssignment))!;
        assignType.GetIndexes().Should().Contain(ix =>
            ix.GetDatabaseName() == "UX_BACProjectAssignments_Tenant_Appointment_Project_Active" &&
            ix.IsUnique);
    }

    // ── B0.2c Integration-Style Tests (Real FileRegistryService + Real FileAccessPolicyService) ──

    private static (FileRegistryService Registry, Mock<IFileStorageService> StorageMock) CreateRealFileRegistry(
        ApplicationDbContext db,
        Guid activeTenantId,
        int staleRecoveryMinutes = 1)
    {
        var storageMock = new Mock<IFileStorageService>();
        storageMock
            .Setup(s => s.CopyTempToPermanentAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        storageMock
            .Setup(s => s.DeleteBlobByPathAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var policyService = new FileAccessPolicyService(db);
        var opts = Options.Create(new FileRegistryOptions
        {
            EnforceRegistry = true,
            StalePromotionRecoveryMinutes = staleRecoveryMinutes
        });

        var privacyGuardMock = new Mock<IStoragePrivacyGuard>();
        privacyGuardMock
            .Setup(g => g.EnsureContainersPrivateAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "admin")], "TestAuth"))
        };
        var httpContextAccessor = new HttpContextAccessor { HttpContext = httpContext };

        var registry = new FileRegistryService(
            db,
            storageMock.Object,
            policyService,
            opts,
            NullLogger<FileRegistryService>.Instance,
            CreateTenantCtx(activeTenantId),
            httpContextAccessor: httpContextAccessor,
            storagePrivacyGuard: privacyGuardMock.Object);

        return (registry, storageMock);
    }

    private static StoredFileMetadata CreateTempMetadata(Guid fileId, Guid tenantId, string fileName = "appointment-order.pdf") =>
        new()
        {
            Id = fileId,
            TenantId = tenantId,
            ContainerName = AzureBlobStorageService.tempContainerName,
            BlobPath = $"tenants/{tenantId}/temp/{fileId}/{fileName}",
            OriginalFileName = fileName,
            ContentType = "application/pdf",
            FileSizeBytes = 1024,
            LifecycleStatus = FileLifecycleStatus.Temp,
            AccessScope = FileAccessScope.TenantInternal,
            ConfidentialityLevel = FileConfidentialityLevel.Internal,
            UploadedBySub = "admin",
            ExpiresAtUtc = DateTime.UtcNow.AddHours(24),
            CreatedAt = DateTime.UtcNow,
            CreatedBy = "admin"
        };

    [Fact]
    public async Task B02c_RealFileRegistry_CrossTenantFileDenied403_AndSafeTwoPhasePromotionWorksForCreateAndSupersede()
    {
        using var db = CreateDb(tenantId: tenantA);
        var committeeId = Guid.NewGuid();
        var crossTenantFileId = Guid.NewGuid();
        var createFileId = Guid.NewGuid();
        var supersedeFileId = Guid.NewGuid();
        var todayUtc = DateOnly.FromDateTime(DateTime.UtcNow);

        db.BACCommittees!.Add(new BACCommittee { Id = committeeId, TenantId = tenantA, Name = "Main BAC", Code = "BAC-C1", CommitteeType = BACCommitteeType.BAC, IsActive = true });
        db.StoredFileMetadata!.AddRange(
            CreateTempMetadata(crossTenantFileId, tenantB, "tenant-b.pdf"),
            CreateTempMetadata(createFileId, tenantA, "term1-order.pdf"),
            CreateTempMetadata(supersedeFileId, tenantA, "term2-order.pdf"));
        await db.SaveChangesAsync();

        var (registry, storageMock) = CreateRealFileRegistry(db, tenantA);
        var tenantCtx = CreateTenantCtx(tenantA);

        // Spy UoW to assert temp blob is NOT deleted before DB commit completes
        var innerUow = CreateUow(db);
        var tempDeletedBeforeCommit = false;
        var metadataWasPendingDuringCommit = false;
        var uowSpy = new Mock<IUnitOfWork>();
        uowSpy.SetupGet(u => u.BACCommitteeRepository).Returns(innerUow.BACCommitteeRepository);
        uowSpy.SetupGet(u => u.BACAppointmentRepository).Returns(innerUow.BACAppointmentRepository);
        uowSpy.SetupGet(u => u.UserRepository).Returns(innerUow.UserRepository);
        uowSpy.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns((CancellationToken ct) => innerUow.SaveChangesAsync(ct));
        uowSpy.Setup(u => u.ExecuteInTransactionAsync(It.IsAny<Func<Task>>(), It.IsAny<CancellationToken>()))
            .Returns(async (Func<Task> op, CancellationToken ct) =>
            {
                // Right before DB commit runs, temp blob must NOT have been deleted and metadata must be PendingPromotion
                var deleteCalls = storageMock.Invocations.Count(i => i.Method.Name == nameof(IFileStorageService.DeleteBlobByPathAsync));
                if (deleteCalls > 0)
                    tempDeletedBeforeCommit = true;

                var pendingCount = await db.StoredFileMetadata!.IgnoreQueryFilters()
                    .CountAsync(f => f.LifecycleStatus == FileLifecycleStatus.PendingPromotion, ct);
                if (pendingCount > 0)
                    metadataWasPendingDuringCommit = true;

                await op();
            });

        var createHandler = new CreateBACAppointmentCommandHandler(uowSpy.Object, tenantCtx, NullLogger<CreateBACAppointmentCommandHandler>.Instance, registry);
        var supersedeHandler = new SupersedeBACAppointmentCommandHandler(uowSpy.Object, tenantCtx, NullLogger<SupersedeBACAppointmentCommandHandler>.Instance, registry);

        // 1. Cross-tenant file authorization fails via real FileAccessPolicyService -> ForbiddenException (403)
        await Assert.ThrowsAsync<ForbiddenException>(() => createHandler.Handle(new CreateBACAppointmentCommand(
            new CreateBACAppointmentRequest(committeeId, "Dr. Cross", "Chair", "VP", BACAppointmentRole.Chairperson, null,
                BACAppointmentScope.CommitteeStanding, "SO-CT", todayUtc, "HoPE", todayUtc, todayUtc.AddDays(90), SupportingDocumentFileId: crossTenantFileId),
            "admin"), CancellationToken.None));

        (await db.BACAppointments!.CountAsync()).Should().Be(0);
        storageMock.Verify(s => s.CopyTempToPermanentAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);

        // 2. Create follows safe two-phase sequence: Stage -> Commit (temp intact!) -> Finalize (Permanent + temp deleted)
        var createdId = (await createHandler.Handle(new CreateBACAppointmentCommand(
            new CreateBACAppointmentRequest(committeeId, "Engr. First", "Chair", "Admin", BACAppointmentRole.Chairperson, null,
                BACAppointmentScope.CommitteeStanding, "SO-T1", todayUtc, "HoPE", todayUtc, todayUtc.AddDays(90), SupportingDocumentFileId: createFileId),
            "admin"), CancellationToken.None)).Data!.Id;

        tempDeletedBeforeCommit.Should().BeFalse("temp blob must never be deleted before DB commit");
        metadataWasPendingDuringCommit.Should().BeTrue("metadata must be PendingPromotion during DB commit");

        var term1File = await db.StoredFileMetadata!.IgnoreQueryFilters().FirstAsync(f => f.Id == createFileId);
        term1File.LifecycleStatus.Should().Be(FileLifecycleStatus.Permanent);
        term1File.OwnerResourceType.Should().Be("BACAppointment");
        term1File.OwnerResourceId.Should().Be(createdId);
        storageMock.Verify(s => s.DeleteBlobByPathAsync(AzureBlobStorageService.tempContainerName, It.Is<string>(p => p.Contains("term1-order.pdf")), It.IsAny<CancellationToken>()), Times.Once);

        // 3. Supersede follows the exact same safe two-phase sequence
        var supersedeId = (await supersedeHandler.Handle(new SupersedeBACAppointmentCommand(
            createdId,
            new SupersedeBACAppointmentRequest("Engr. Second", "Chair", "Admin", BACAppointmentRole.Chairperson, null,
                BACAppointmentScope.CommitteeStanding, "SO-T2", todayUtc, "HoPE", todayUtc, todayUtc.AddDays(180),
                "Reconstituted", SupportingDocumentFileId: supersedeFileId, ActivateImmediately: true),
            "admin"), CancellationToken.None)).Data!.Id;

        var term2File = await db.StoredFileMetadata!.IgnoreQueryFilters().FirstAsync(f => f.Id == supersedeFileId);
        term2File.LifecycleStatus.Should().Be(FileLifecycleStatus.Permanent);
        term2File.OwnerResourceType.Should().Be("BACAppointment");
        term2File.OwnerResourceId.Should().Be(supersedeId);
        storageMock.Verify(s => s.DeleteBlobByPathAsync(AzureBlobStorageService.tempContainerName, It.Is<string>(p => p.Contains("term2-order.pdf")), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task B02c_RealFileRegistry_DeterministicCommitFailureCompensates_AndUncertainCommitPreservesStagedFile()
    {
        using var db = CreateDb(tenantId: tenantA);
        var committeeId = Guid.NewGuid();
        var priorId = Guid.NewGuid();
        var detFailFileId = Guid.NewGuid();
        var uncertainCreateFileId = Guid.NewGuid();
        var uncertainSupersedeFileId = Guid.NewGuid();
        var todayUtc = DateOnly.FromDateTime(DateTime.UtcNow);

        var committee = new BACCommittee { Id = committeeId, TenantId = tenantA, Name = "Main BAC", Code = "BAC-C2", CommitteeType = BACCommitteeType.BAC, IsActive = true };
        var prior = new BACAppointment
        {
            Id = priorId,
            TenantId = tenantA,
            BACCommitteeId = committeeId,
            OfficialName = "Prior Chair",
            AppointmentOrderNumber = "SO-PRIOR",
            AppointingAuthority = "HoPE",
            EffectiveFrom = todayUtc,
            Status = BACAppointmentStatus.Active
        };
        db.BACCommittees!.Add(committee);
        db.BACAppointments!.Add(prior);
        db.StoredFileMetadata!.AddRange(
            CreateTempMetadata(detFailFileId, tenantA, "det-fail.pdf"),
            CreateTempMetadata(uncertainCreateFileId, tenantA, "uncertain-create.pdf"),
            CreateTempMetadata(uncertainSupersedeFileId, tenantA, "uncertain-supersede.pdf"));
        await db.SaveChangesAsync();

        var (registry, storageMock) = CreateRealFileRegistry(db, tenantA);
        var innerUow = CreateUow(db);
        var tenantCtx = CreateTenantCtx(tenantA);

        // A. Deterministic DB failure (ConcurrencyConflictException) -> Compensates staged file cleanly, no appointment persisted
        var detFailUow = new Mock<IUnitOfWork>();
        detFailUow.SetupGet(u => u.BACCommitteeRepository).Returns(innerUow.BACCommitteeRepository);
        detFailUow.SetupGet(u => u.BACAppointmentRepository).Returns(innerUow.BACAppointmentRepository);
        detFailUow.Setup(u => u.ExecuteInTransactionAsync(It.IsAny<Func<Task>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ConcurrencyConflictException("Deterministic DB conflict"));

        var detCreateHandler = new CreateBACAppointmentCommandHandler(detFailUow.Object, tenantCtx, NullLogger<CreateBACAppointmentCommandHandler>.Instance, registry);
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => detCreateHandler.Handle(new CreateBACAppointmentCommand(
            new CreateBACAppointmentRequest(committeeId, "Det Fail", "Chair", "Unit", BACAppointmentRole.Chairperson, null,
                BACAppointmentScope.CommitteeStanding, "SO-DET", todayUtc, "HoPE", todayUtc, todayUtc.AddDays(90), SupportingDocumentFileId: detFailFileId),
            "admin"), CancellationToken.None));

        var detFile = await db.StoredFileMetadata!.IgnoreQueryFilters().FirstAsync(f => f.Id == detFailFileId);
        detFile.LifecycleStatus.Should().Be(FileLifecycleStatus.Deleted);
        detFile.IsDeleted.Should().BeTrue();
        (await db.BACAppointments!.CountAsync()).Should().Be(1); // only prior remains

        // B. Uncertain commit failure (TimeoutException) in Create & Supersede -> preserves PendingPromotion & NEVER deletes temp blob
        var uncertainUow = new Mock<IUnitOfWork>();
        uncertainUow.SetupGet(u => u.BACCommitteeRepository).Returns(innerUow.BACCommitteeRepository);
        uncertainUow.SetupGet(u => u.BACAppointmentRepository).Returns(innerUow.BACAppointmentRepository);
        uncertainUow.Setup(u => u.ExecuteInTransactionAsync(It.IsAny<Func<Task>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("Network drop during commit"));

        var uncertainCreateHandler = new CreateBACAppointmentCommandHandler(uncertainUow.Object, tenantCtx, NullLogger<CreateBACAppointmentCommandHandler>.Instance, registry);
        var uncertainSupersedeHandler = new SupersedeBACAppointmentCommandHandler(uncertainUow.Object, tenantCtx, NullLogger<SupersedeBACAppointmentCommandHandler>.Instance, registry);

        await Assert.ThrowsAsync<TimeoutException>(() => uncertainCreateHandler.Handle(new CreateBACAppointmentCommand(
            new CreateBACAppointmentRequest(committeeId, "Uncertain Create", "Chair", "Unit", BACAppointmentRole.Chairperson, null,
                BACAppointmentScope.CommitteeStanding, "SO-UC1", todayUtc, "HoPE", todayUtc, todayUtc.AddDays(90), SupportingDocumentFileId: uncertainCreateFileId),
            "admin"), CancellationToken.None));

        await Assert.ThrowsAsync<TimeoutException>(() => uncertainSupersedeHandler.Handle(new SupersedeBACAppointmentCommand(
            priorId,
            new SupersedeBACAppointmentRequest("Uncertain Supersede", "Chair", "Unit", BACAppointmentRole.Chairperson, null,
                BACAppointmentScope.CommitteeStanding, "SO-UC2", todayUtc, "HoPE", todayUtc, todayUtc.AddDays(90), "Reconstituted", SupportingDocumentFileId: uncertainSupersedeFileId),
            "admin"), CancellationToken.None));

        var uc1 = await db.StoredFileMetadata!.IgnoreQueryFilters().FirstAsync(f => f.Id == uncertainCreateFileId);
        var uc2 = await db.StoredFileMetadata!.IgnoreQueryFilters().FirstAsync(f => f.Id == uncertainSupersedeFileId);
        uc1.LifecycleStatus.Should().Be(FileLifecycleStatus.PendingPromotion);
        uc1.IsDeleted.Should().BeFalse();
        uc1.OwnerResourceType.Should().Be("BACAppointment");
        uc2.LifecycleStatus.Should().Be(FileLifecycleStatus.PendingPromotion);
        uc2.IsDeleted.Should().BeFalse();
        uc2.OwnerResourceType.Should().Be("BACAppointment");

        storageMock.Verify(s => s.DeleteBlobByPathAsync(AzureBlobStorageService.tempContainerName, It.Is<string>(p => p.Contains("uncertain-create.pdf")), It.IsAny<CancellationToken>()), Times.Never);
        storageMock.Verify(s => s.DeleteBlobByPathAsync(AzureBlobStorageService.tempContainerName, It.Is<string>(p => p.Contains("uncertain-supersede.pdf")), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task B02c_RealFileRegistry_RecoveryFinalizesCommittedOwner_CompensatesMissingOwner_AndIsIdempotent()
    {
        using var db = CreateDb(tenantId: tenantA);
        var committeeId = Guid.NewGuid();
        var committedApptId = Guid.NewGuid();
        var missingApptId = Guid.NewGuid();
        var committedFileId = Guid.NewGuid();
        var orphanFileId = Guid.NewGuid();
        var staleTimestamp = DateTime.UtcNow.AddMinutes(-15);
        var todayUtc = DateOnly.FromDateTime(DateTime.UtcNow);

        db.BACCommittees!.Add(new BACCommittee { Id = committeeId, TenantId = tenantA, Name = "Main BAC", Code = "BAC-REC", CommitteeType = BACCommitteeType.BAC, IsActive = true });
        db.BACAppointments!.Add(new BACAppointment
        {
            Id = committedApptId,
            TenantId = tenantA,
            BACCommitteeId = committeeId,
            OfficialName = "Committed Member",
            AppointmentOrderNumber = "SO-REC-1",
            AppointingAuthority = "HoPE",
            EffectiveFrom = todayUtc,
            Status = BACAppointmentStatus.Draft,
            SupportingDocumentFileId = committedFileId
        });

        var committedMeta = CreateTempMetadata(committedFileId, tenantA, "committed-order.pdf");
        committedMeta.LifecycleStatus = FileLifecycleStatus.PendingPromotion;
        committedMeta.PromotionStartedAtUtc = staleTimestamp;
        committedMeta.OwnerResourceType = "BACAppointment";
        committedMeta.OwnerResourceId = committedApptId;

        var orphanMeta = CreateTempMetadata(orphanFileId, tenantA, "orphan-order.pdf");
        orphanMeta.LifecycleStatus = FileLifecycleStatus.PendingPromotion;
        orphanMeta.PromotionStartedAtUtc = staleTimestamp;
        orphanMeta.OwnerResourceType = "BACAppointment";
        orphanMeta.OwnerResourceId = missingApptId;

        db.StoredFileMetadata!.AddRange(committedMeta, orphanMeta);
        await db.SaveChangesAsync();

        var (registry, storageMock) = CreateRealFileRegistry(db, tenantA, staleRecoveryMinutes: 5);

        // First recovery pass: finalizes committed owner, compensates missing owner
        var firstPass = await registry.RecoverIncompletePromotionsAsync(CancellationToken.None);
        firstPass.FinalizedCount.Should().Be(1);
        firstPass.CompensatedCount.Should().Be(1);
        firstPass.FailedCount.Should().Be(0);

        var finalizedFile = await db.StoredFileMetadata!.IgnoreQueryFilters().FirstAsync(f => f.Id == committedFileId);
        finalizedFile.LifecycleStatus.Should().Be(FileLifecycleStatus.Permanent);
        finalizedFile.IsDeleted.Should().BeFalse();

        var compensatedFile = await db.StoredFileMetadata!.IgnoreQueryFilters().FirstAsync(f => f.Id == orphanFileId);
        compensatedFile.LifecycleStatus.Should().Be(FileLifecycleStatus.Deleted);
        compensatedFile.IsDeleted.Should().BeTrue();

        // Second recovery pass: idempotent (no-op)
        storageMock.Invocations.Clear();
        var secondPass = await registry.RecoverIncompletePromotionsAsync(CancellationToken.None);
        secondPass.FinalizedCount.Should().Be(0);
        secondPass.CompensatedCount.Should().Be(0);
        secondPass.FailedCount.Should().Be(0);
        storageMock.Invocations.Should().BeEmpty();
    }
}

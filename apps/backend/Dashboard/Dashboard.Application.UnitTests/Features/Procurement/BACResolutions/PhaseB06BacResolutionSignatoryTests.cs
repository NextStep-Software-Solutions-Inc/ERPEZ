using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Shared.Authorization;
using ERPEZ.Api.Controllers;
using ERPEZ.Application.Features.Procurement.BACResolutions.Commands.ApproveBACResolution;
using ERPEZ.Application.Features.Procurement.BACResolutions.Queries.GetBACResolutionSignatoriesPreview;
using ERPEZ.Application.Features.Procurement.BACResolutions.Services;
using ERPEZ.Application.Features.Procurement.Projects.Commands.ApproveProcurementProject;
using ERPEZ.Application.Features.Procurement.Projects.Commands.GenerateBacResolutionDocument;
using ERPEZ.Application.Features.Procurement.Projects.Commands.UpdateProcurementProject;
using ERPEZ.Application.Features.Procurement.Projects.Commands.UpdateProcurementProjectStatus;
using ERPEZ.Application.Interfaces;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Shared.Constants;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Enums;
using ERPEZ.Infrastructure.Persistence;
using ERPEZ.Infrastructure.Services.Renderers.Pdf;
using ERPEZ.Shared.Exceptions;
using ERPEZ.Shared.Interfaces;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using QuestPDF.Infrastructure;
using Sieve.Services;
using Xunit;

namespace ERPEZ.Application.UnitTests.Features.Procurement.BACResolutions;

public class PhaseB06BacResolutionSignatoryTests
{
    private static (ApplicationDbContext Db, UnitOfWork Uow, Mock<ITenantContextService> TenantMock, Guid TenantId) CreateContext(Guid? tenantIdOverride = null)
    {
        var tenantId = tenantIdOverride ?? Guid.NewGuid();
        var tenantMock = new Mock<ITenantContextService>();
        tenantMock.Setup(t => t.IsResolved).Returns(true);
        tenantMock.Setup(t => t.TenantId).Returns(tenantId);

        var reqCtxMock = new Mock<ITenantRequestContext>();
        reqCtxMock.SetupGet(t => t.IsResolved).Returns(true);
        reqCtxMock.SetupGet(t => t.TenantId).Returns(tenantId);

        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase($"B06_BacResSignatory_{Guid.NewGuid()}")
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        var db = new ApplicationDbContext(options, reqCtxMock.Object);
        var sp = new Mock<IServiceProvider>();
        sp.Setup(s => s.GetService(typeof(ISieveProcessor))).Returns(Mock.Of<ISieveProcessor>());
        var uow = new UnitOfWork(db, sp.Object);
        return (db, uow, tenantMock, tenantId);
    }

    private static BacResolutionSignatoryResolver CreateResolver(UnitOfWork uow, Dictionary<string, string?>? configValues = null)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(configValues ?? new Dictionary<string, string?>
            {
                ["BacDocument:HeadOfAgencyName"] = "ATTY. DIONEL O. ALBINA",
                ["BacDocument:HeadOfAgencyTitle"] = "CHANCELLOR, USTP - CDO"
            })
            .Build();
        return new BacResolutionSignatoryResolver(uow, config, NullLogger<BacResolutionSignatoryResolver>.Instance);
    }

    private static Mock<ERPEZ.Application.Interfaces.ICurrentUserService> CreateCurrentUser(string userId, string name)
    {
        var mock = new Mock<ERPEZ.Application.Interfaces.ICurrentUserService>();
        mock.Setup(u => u.UserId).Returns(userId);
        mock.Setup(u => u.Name).Returns(name);
        mock.Setup(u => u.Username).Returns(name);
        mock.Setup(u => u.Roles).Returns(["BAC Member"]);
        return mock;
    }

    // ── 1. Historical Validity: Expired, Replaced, Revoked, Draft-Never-Activated ──

    [Fact]
    public void HistoricalValidity_LaterExpired_IsValidOnHistoricalDate_WhileCurrentIsEffectiveOnRemainsFalse()
    {
        var appt = new BACAppointment
        {
            Id = Guid.NewGuid(),
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2026, 6, 30),
            Status = BACAppointmentStatus.Expired,
            ActivatedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        };

        // Current-day live verification remains unchanged (Safeguard A)
        appt.IsEffectiveOn(new DateOnly(2026, 5, 15)).Should().BeFalse();

        // Historical resolution on May 15 recognizes the appointment
        appt.WasHistoricallyEffectiveOn(new DateOnly(2026, 5, 15)).Should().BeTrue();
        // Outside EffectiveTo is excluded
        appt.WasHistoricallyEffectiveOn(new DateOnly(2026, 7, 1)).Should().BeFalse();
    }

    [Fact]
    public async Task HistoricalValidity_LaterReplaced_ResolvesPriorOnEarlierDate_AndReplacementOnLaterDate()
    {
        var (db, uow, _, tenantId) = CreateContext();
        var bac1 = new BACCommittee { Id = Guid.NewGuid(), TenantId = tenantId, Name = "Bids and Awards Committee I", Code = "BAC-I", CommitteeType = BACCommitteeType.BAC, IsActive = true };
        db.BACCommittees!.Add(bac1);

        var chairA = new BACAppointment
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            BACCommitteeId = bac1.Id,
            OfficialName = "ATTY. CHAIRPERSON A",
            AppointmentRole = BACAppointmentRole.Chairperson,
            AppointmentOrderNumber = "SO-2026-001",
            AppointmentDate = new DateOnly(2026, 1, 1),
            AppointingAuthority = "HoPE",
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            Status = BACAppointmentStatus.Replaced,
            ActivatedAtUtc = new DateTime(2026, 1, 1, 1, 0, 0, DateTimeKind.Utc),
            SupersededAtUtc = new DateTime(2026, 7, 1, 8, 0, 0, DateTimeKind.Utc),
            SupersessionReason = "Mid-year reconstitution"
        };
        var chairB = new BACAppointment
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            BACCommitteeId = bac1.Id,
            OfficialName = "ATTY. CHAIRPERSON B",
            AppointmentRole = BACAppointmentRole.Chairperson,
            AppointmentOrderNumber = "SO-2026-002",
            AppointmentDate = new DateOnly(2026, 7, 1),
            AppointingAuthority = "HoPE",
            EffectiveFrom = new DateOnly(2026, 7, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            Status = BACAppointmentStatus.Active,
            ActivatedAtUtc = new DateTime(2026, 7, 1, 8, 0, 0, DateTimeKind.Utc),
            SupersedesAppointmentId = chairA.Id
        };
        db.BACAppointments!.AddRange(chairA, chairB);

        var project = new ProcurementProject { Id = Guid.NewGuid(), TenantId = tenantId, Title = "P1", BACCommitteeId = bac1.Id, Status = "Draft" };
        db.ProcurementProjects!.Add(project);
        await db.SaveChangesAsync();

        var resolver = CreateResolver(uow);

        var resBefore = new BACResolution { Id = Guid.NewGuid(), TenantId = tenantId, ProcurementProjectId = project.Id, BACCommitteeId = bac1.Id, ResolutionNumber = "RES-MAY", DateResolved = new DateTime(2026, 5, 15, 0, 0, 0, DateTimeKind.Utc), Status = "Draft" };
        var resolvedBefore = await resolver.ResolveAsync(project, resBefore);
        resolvedBefore.IsValidForFinalization.Should().BeTrue();
        resolvedBefore.Snapshot.BacMembers.Select(m => m.FullName).Should().ContainSingle().Which.Should().Be("ATTY. CHAIRPERSON A");

        var resAfter = new BACResolution { Id = Guid.NewGuid(), TenantId = tenantId, ProcurementProjectId = project.Id, BACCommitteeId = bac1.Id, ResolutionNumber = "RES-JUL", DateResolved = new DateTime(2026, 7, 15, 0, 0, 0, DateTimeKind.Utc), Status = "Draft" };
        var resolvedAfter = await resolver.ResolveAsync(project, resAfter);
        resolvedAfter.IsValidForFinalization.Should().BeTrue();
        resolvedAfter.Snapshot.BacMembers.Select(m => m.FullName).Should().ContainSingle().Which.Should().Be("ATTY. CHAIRPERSON B");
    }

    [Fact]
    public void HistoricalValidity_LaterRevoked_And_DraftNeverActivated()
    {
        var revokedAfter = new BACAppointment
        {
            Id = Guid.NewGuid(),
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            Status = BACAppointmentStatus.Revoked,
            ActivatedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            RevokedAtUtc = new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc)
        };
        revokedAfter.WasHistoricallyEffectiveOn(new DateOnly(2026, 5, 15)).Should().BeTrue();
        revokedAfter.WasHistoricallyEffectiveOn(new DateOnly(2026, 8, 1)).Should().BeFalse();
        revokedAfter.WasHistoricallyEffectiveOn(new DateOnly(2026, 8, 15)).Should().BeFalse();

        // Draft closed before ever being activated (ActivatedAtUtc == null)
        var neverActivatedRevoked = new BACAppointment
        {
            Id = Guid.NewGuid(),
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            Status = BACAppointmentStatus.Revoked,
            ActivatedAtUtc = null,
            RevokedAtUtc = new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc)
        };
        neverActivatedRevoked.WasHistoricallyEffectiveOn(new DateOnly(2026, 5, 15)).Should().BeFalse();
    }

    // ── 2. Safeguard A: Same-Day Supersession Ambiguity Fails Safely ──

    [Fact]
    public async Task SameDaySupersession_FailsSafelyWithBlockingError()
    {
        var (db, uow, _, tenantId) = CreateContext();
        var bac1 = new BACCommittee { Id = Guid.NewGuid(), TenantId = tenantId, Name = "BAC I", Code = "BAC-I", CommitteeType = BACCommitteeType.BAC, IsActive = true };
        db.BACCommittees!.Add(bac1);

        var prior = new BACAppointment
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            BACCommitteeId = bac1.Id,
            OfficialName = "PRIOR CHAIR",
            AppointmentRole = BACAppointmentRole.Chairperson,
            AppointmentOrderNumber = "SO-1",
            AppointmentDate = new DateOnly(2026, 1, 1),
            AppointingAuthority = "HoPE",
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            Status = BACAppointmentStatus.Replaced,
            ActivatedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            SupersededAtUtc = new DateTime(2026, 7, 1, 10, 0, 0, DateTimeKind.Utc)
        };
        var replacement = new BACAppointment
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            BACCommitteeId = bac1.Id,
            OfficialName = "NEW CHAIR",
            AppointmentRole = BACAppointmentRole.Chairperson,
            AppointmentOrderNumber = "SO-2",
            AppointmentDate = new DateOnly(2026, 7, 1),
            AppointingAuthority = "HoPE",
            EffectiveFrom = new DateOnly(2026, 7, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            Status = BACAppointmentStatus.Active,
            ActivatedAtUtc = new DateTime(2026, 7, 1, 10, 0, 0, DateTimeKind.Utc),
            SupersedesAppointmentId = prior.Id
        };
        db.BACAppointments!.AddRange(prior, replacement);

        var project = new ProcurementProject { Id = Guid.NewGuid(), TenantId = tenantId, Title = "P-SameDay", BACCommitteeId = bac1.Id, Status = "Draft" };
        db.ProcurementProjects!.Add(project);
        await db.SaveChangesAsync();

        var resSameDay = new BACResolution { Id = Guid.NewGuid(), TenantId = tenantId, ProcurementProjectId = project.Id, BACCommitteeId = bac1.Id, ResolutionNumber = "RES-SAME", DateResolved = new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc), Status = "Submitted" };

        var resolved = await CreateResolver(uow).ResolveAsync(project, resSameDay);
        resolved.IsValidForFinalization.Should().BeFalse();
        resolved.BlockingErrors.Should().Contain(e => e.Contains("Ambiguous same-day BAC appointment supersession"));
    }

    // ── 3. Multi-Committee Isolation (BAC-I vs BAC-V), Ambiguity & No Silent Legacy Fallback ──

    [Fact]
    public async Task MultiCommittee_ResolvesCorrectCommitteeAndPreservesRomanNumerals_AndFailsClosedWhenUnset()
    {
        var (db, uow, _, tenantId) = CreateContext();
        var bac1 = new BACCommittee { Id = Guid.NewGuid(), TenantId = tenantId, Name = "Bids and Awards Committee I", Code = "BAC-I", CommitteeType = BACCommitteeType.BAC, IsActive = true };
        var bac5 = new BACCommittee { Id = Guid.NewGuid(), TenantId = tenantId, Name = "Bids and Awards Committee V", Code = "BAC-V", CommitteeType = BACCommitteeType.BAC, IsActive = true };
        db.BACCommittees!.AddRange(bac1, bac5);

        // Legacy BACMember present — must NEVER be mixed or used once tenant is onboarded
        db.BACMembers!.Add(new BACMember { Id = Guid.NewGuid(), TenantId = tenantId, FullName = "LEGACY STALE CHAIR", Role = "Chairperson", IsActive = true, Order = 1 });

        db.BACAppointments!.AddRange(
            new BACAppointment { Id = Guid.NewGuid(), TenantId = tenantId, BACCommitteeId = bac1.Id, OfficialName = "ATTY. JONATHAN S. OCHE", AppointmentRole = BACAppointmentRole.Chairperson, AppointmentOrderNumber = "SO-1", AppointmentDate = new DateOnly(2026, 1, 1), AppointingAuthority = "HoPE", EffectiveFrom = new DateOnly(2026, 1, 1), Status = BACAppointmentStatus.Active, ActivatedAtUtc = DateTime.UtcNow },
            new BACAppointment { Id = Guid.NewGuid(), TenantId = tenantId, BACCommitteeId = bac1.Id, OfficialName = "ATTY. NIVRA LYN K. EMPIALES", AppointmentRole = BACAppointmentRole.ViceChairperson, AppointmentOrderNumber = "SO-2", AppointmentDate = new DateOnly(2026, 1, 1), AppointingAuthority = "HoPE", EffectiveFrom = new DateOnly(2026, 1, 1), Status = BACAppointmentStatus.Active, ActivatedAtUtc = DateTime.UtcNow },
            // Alternate & Secretariat must be excluded automatically
            new BACAppointment { Id = Guid.NewGuid(), TenantId = tenantId, BACCommitteeId = bac1.Id, OfficialName = "ALTERNATE MEMBER", AppointmentRole = BACAppointmentRole.AlternateMember, AppointmentOrderNumber = "SO-ALT", AppointmentDate = new DateOnly(2026, 1, 1), AppointingAuthority = "HoPE", EffectiveFrom = new DateOnly(2026, 1, 1), Status = BACAppointmentStatus.Active, ActivatedAtUtc = DateTime.UtcNow },
            new BACAppointment { Id = Guid.NewGuid(), TenantId = tenantId, BACCommitteeId = bac5.Id, OfficialName = "ATTY. MICHELLE MARAVILLOSA-BACARRA", AppointmentRole = BACAppointmentRole.Chairperson, AppointmentOrderNumber = "SO-6", AppointmentDate = new DateOnly(2026, 1, 1), AppointingAuthority = "HoPE", EffectiveFrom = new DateOnly(2026, 1, 1), Status = BACAppointmentStatus.Active, ActivatedAtUtc = DateTime.UtcNow },
            new BACAppointment { Id = Guid.NewGuid(), TenantId = tenantId, BACCommitteeId = bac5.Id, OfficialName = "ATTY. NIVRA LYN K. EMPIALES", AppointmentRole = BACAppointmentRole.RegularMember, AppointmentOrderNumber = "SO-9", AppointmentDate = new DateOnly(2026, 1, 1), AppointingAuthority = "HoPE", EffectiveFrom = new DateOnly(2026, 1, 1), Status = BACAppointmentStatus.Active, ActivatedAtUtc = DateTime.UtcNow }
        );

        var projBac1 = new ProcurementProject { Id = Guid.NewGuid(), TenantId = tenantId, Title = "GAA", BACCommitteeId = bac1.Id, Status = "Draft" };
        var projBac5 = new ProcurementProject { Id = Guid.NewGuid(), TenantId = tenantId, Title = "IGP", BACCommitteeId = bac5.Id, Status = "Draft" };
        var projUnset = new ProcurementProject { Id = Guid.NewGuid(), TenantId = tenantId, Title = "Unset", BACCommitteeId = null, Status = "Draft" };
        db.ProcurementProjects!.AddRange(projBac1, projBac5, projUnset);
        await db.SaveChangesAsync();

        var resolver = CreateResolver(uow);

        var r1 = await resolver.ResolveAsync(projBac1, new BACResolution { Id = Guid.NewGuid(), TenantId = tenantId, ProcurementProjectId = projBac1.Id, ResolutionNumber = "MOP-1", DateResolved = new DateTime(2026, 8, 17, 0, 0, 0, DateTimeKind.Utc) });
        r1.IsValidForFinalization.Should().BeTrue();
        r1.Snapshot.CommitteeCode.Should().Be("BAC-I");
        r1.Snapshot.BacMembers.Should().HaveCount(2);
        r1.Snapshot.BacMembers.Should().Contain(m => m.FullName == "ATTY. JONATHAN S. OCHE" && m.RoleLabel == "BAC I Chairperson");
        r1.Snapshot.BacMembers.Should().Contain(m => m.FullName == "ATTY. NIVRA LYN K. EMPIALES" && m.RoleLabel == "BAC I Vice-Chairperson");
        r1.Snapshot.BacMembers.Should().NotContain(m => m.FullName == "ALTERNATE MEMBER");
        r1.Snapshot.BacMembers.Should().NotContain(m => m.FullName == "LEGACY STALE CHAIR");

        var r5 = await resolver.ResolveAsync(projBac5, new BACResolution { Id = Guid.NewGuid(), TenantId = tenantId, ProcurementProjectId = projBac5.Id, ResolutionNumber = "IGP-1", DateResolved = new DateTime(2026, 7, 15, 0, 0, 0, DateTimeKind.Utc) });
        r5.IsValidForFinalization.Should().BeTrue();
        r5.Snapshot.CommitteeCode.Should().Be("BAC-V");
        r5.Snapshot.BacMembers.Should().Contain(m => m.FullName == "ATTY. MICHELLE MARAVILLOSA-BACARRA" && m.RoleLabel == "BAC V Chairperson");
        r5.Snapshot.BacMembers.Should().Contain(m => m.FullName == "ATTY. NIVRA LYN K. EMPIALES" && m.RoleLabel == "BAC V Regular Member");

        // Unset committee with 2 BAC committees must fail closed — never guess or fall back to legacy
        var rUnset = await resolver.ResolveAsync(projUnset, new BACResolution { Id = Guid.NewGuid(), TenantId = tenantId, ProcurementProjectId = projUnset.Id, ResolutionNumber = "UNSET-1", DateResolved = new DateTime(2026, 7, 15, 0, 0, 0, DateTimeKind.Utc) });
        rUnset.IsValidForFinalization.Should().BeFalse();
        rUnset.Snapshot.SourceMode.Should().Be(BacResolutionSignatorySourceMode.Appointments);
        rUnset.Snapshot.BacMembers.Should().BeEmpty();
        rUnset.BlockingErrors.Should().Contain(e => e.Contains("Multiple BAC committees"));
    }

    // ── 4. TWG-Only Tenant NOT Falsely Onboarded & Single-Committee Historical Auto-Resolution Safety ──

    [Fact]
    public async Task TwgOnlyTenant_RemainsLegacyCompatible_AndHistoricalInactiveBacPreventsAutoResolution()
    {
        var (db, uow, _, tenantId) = CreateContext();
        // Only a TWG committee exists (0 BAC committees)
        var twg = new BACCommittee { Id = Guid.NewGuid(), TenantId = tenantId, Name = "IT TWG", Code = "TWG-IT", CommitteeType = BACCommitteeType.TWG, IsActive = true };
        db.BACCommittees!.Add(twg);
        db.BACAppointments!.Add(new BACAppointment { Id = Guid.NewGuid(), TenantId = tenantId, BACCommitteeId = twg.Id, OfficialName = "ENGR. TWG LEAD", AppointmentRole = BACAppointmentRole.TWGChairperson, AppointmentOrderNumber = "SO-TWG", AppointmentDate = new DateOnly(2026, 1, 1), AppointingAuthority = "HoPE", EffectiveFrom = new DateOnly(2026, 1, 1), Status = BACAppointmentStatus.Active, ActivatedAtUtc = DateTime.UtcNow });
        db.BACMembers!.Add(new BACMember { Id = Guid.NewGuid(), TenantId = tenantId, FullName = "LEGACY BAC CHAIR", Role = "Chairperson", IsActive = true, Order = 1 });
        var project = new ProcurementProject { Id = Guid.NewGuid(), TenantId = tenantId, Title = "LegacyProj", Status = "Draft" };
        db.ProcurementProjects!.Add(project);
        await db.SaveChangesAsync();

        var resolver = CreateResolver(uow);
        var res = new BACResolution { Id = Guid.NewGuid(), TenantId = tenantId, ProcurementProjectId = project.Id, ResolutionNumber = "LEG-1", DateResolved = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc) };

        var legacyResolved = await resolver.ResolveAsync(project, res);
        legacyResolved.IsValidForFinalization.Should().BeTrue();
        legacyResolved.Snapshot.SourceMode.Should().Be(BacResolutionSignatorySourceMode.LegacyFallback);
        legacyResolved.Snapshot.BacMembers.Select(m => m.FullName).Should().Contain("LEGACY BAC CHAIR");

        // Now add 1 inactive historical BAC and 1 active BAC -> must NOT auto-resolve when BACCommitteeId is null
        db.BACCommittees!.AddRange(
            new BACCommittee { Id = Guid.NewGuid(), TenantId = tenantId, Name = "Old BAC", Code = "BAC-OLD", CommitteeType = BACCommitteeType.BAC, IsActive = false },
            new BACCommittee { Id = Guid.NewGuid(), TenantId = tenantId, Name = "New BAC", Code = "BAC-NEW", CommitteeType = BACCommitteeType.BAC, IsActive = true }
        );
        await db.SaveChangesAsync();

        var ambiguous = await resolver.ResolveAsync(project, res);
        ambiguous.IsValidForFinalization.Should().BeFalse();
        ambiguous.BlockingErrors.Should().Contain(e => e.Contains("Multiple BAC committees"));
    }

    // ── 5. Dedicated ApproveBACResolutionCommand: Atomic Snapshot, Immutability & Tenant Isolation ──

    [Fact]
    public async Task ApproveBACResolutionCommand_LocksImmutableSnapshotAtomically_AndEnforcesTenantIsolation()
    {
        var (db, uow, tenantMock, tenantId) = CreateContext();
        var bac1 = new BACCommittee { Id = Guid.NewGuid(), TenantId = tenantId, Name = "Bids and Awards Committee I", Code = "BAC-I", CommitteeType = BACCommitteeType.BAC, IsActive = true };
        db.BACCommittees!.Add(bac1);
        var chair = new BACAppointment { Id = Guid.NewGuid(), TenantId = tenantId, BACCommitteeId = bac1.Id, OfficialName = "ORIGINAL CHAIRPERSON", AppointmentRole = BACAppointmentRole.Chairperson, AppointmentOrderNumber = "SO-1", AppointmentDate = new DateOnly(2026, 1, 1), AppointingAuthority = "HoPE", EffectiveFrom = new DateOnly(2026, 1, 1), Status = BACAppointmentStatus.Active, ActivatedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) };
        db.BACAppointments!.Add(chair);

        var project = new ProcurementProject { Id = Guid.NewGuid(), TenantId = tenantId, Title = "AtomicProj", BACCommitteeId = bac1.Id, Status = "Submitted" };
        var res = new BACResolution { Id = Guid.NewGuid(), TenantId = tenantId, ProcurementProjectId = project.Id, BACCommitteeId = bac1.Id, ResolutionNumber = "RES-LOCK-1", DateResolved = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc), Status = "Submitted" };
        db.ProcurementProjects!.Add(project);
        db.BACResolutions!.Add(res);
        await db.SaveChangesAsync();

        var resolver = CreateResolver(uow);
        var currentUser = CreateCurrentUser(Guid.NewGuid().ToString(), "HoPE Chancellor");
        var handler = new ApproveBACResolutionCommandHandler(
            uow, tenantMock.Object, currentUser.Object, resolver, NullLogger<ApproveBACResolutionCommandHandler>.Instance);

        // Cross-tenant attempt must fail with NotFoundException
        var otherTenantMock = new Mock<ITenantContextService>();
        otherTenantMock.Setup(t => t.IsResolved).Returns(true);
        otherTenantMock.Setup(t => t.TenantId).Returns(Guid.NewGuid());
        var crossTenantHandler = new ApproveBACResolutionCommandHandler(
            uow, otherTenantMock.Object, currentUser.Object, resolver, NullLogger<ApproveBACResolutionCommandHandler>.Instance);
        await Assert.ThrowsAsync<NotFoundException>(() => crossTenantHandler.Handle(new ApproveBACResolutionCommand(res.Id), CancellationToken.None));

        // Approve resolution in owning tenant
        var approved = await handler.Handle(new ApproveBACResolutionCommand(res.Id, "Concurred"), CancellationToken.None);
        approved.Succeeded.Should().BeTrue();
        approved.Data!.BacMembers.Select(m => m.FullName).Should().Contain("ORIGINAL CHAIRPERSON");

        var savedRes = await db.BACResolutions!.FirstAsync(r => r.Id == res.Id);
        savedRes.Status.Should().Be("Approved");
        savedRes.IsSignatoriesLocked.Should().BeTrue();
        savedRes.SignatoriesLockedBy.Should().Be("HoPE Chancellor");

        // Re-approving must fail with ConflictException
        await Assert.ThrowsAsync<ConflictException>(() => handler.Handle(new ApproveBACResolutionCommand(res.Id), CancellationToken.None));

        // Later revoke original chair and add new chair -> locked resolution MUST still resolve ORIGINAL CHAIRPERSON from Snapshot
        chair.Revoke("SO-REV", "Admin", "Reassigned");
        db.BACAppointments!.Add(new BACAppointment { Id = Guid.NewGuid(), TenantId = tenantId, BACCommitteeId = bac1.Id, OfficialName = "REPLACEMENT CHAIRPERSON", AppointmentRole = BACAppointmentRole.Chairperson, AppointmentOrderNumber = "SO-NEW", AppointmentDate = new DateOnly(2026, 1, 1), AppointingAuthority = "HoPE", EffectiveFrom = new DateOnly(2026, 1, 1), Status = BACAppointmentStatus.Active, ActivatedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) });
        await db.SaveChangesAsync();

        var afterMutation = await resolver.ResolveAsync(project, savedRes);
        afterMutation.Snapshot.SourceMode.Should().Be(BacResolutionSignatorySourceMode.Snapshot);
        afterMutation.Snapshot.BacMembers.Select(m => m.FullName).Should().ContainSingle().Which.Should().Be("ORIGINAL CHAIRPERSON");
    }

    // ── 6. Per-Resolution Isolation & Committee Lifecycle Locks ──

    [Fact]
    public async Task ApproveProject_SkipsAlreadyLockedResolution_AndUpdateProjectRejectsCommitteeChangeWhenSubmitted()
    {
        var (db, uow, tenantMock, tenantId) = CreateContext();
        var bac1 = new BACCommittee { Id = Guid.NewGuid(), TenantId = tenantId, Name = "BAC I", Code = "BAC-I", CommitteeType = BACCommitteeType.BAC, IsActive = true };
        var bac5 = new BACCommittee { Id = Guid.NewGuid(), TenantId = tenantId, Name = "BAC V", Code = "BAC-V", CommitteeType = BACCommitteeType.BAC, IsActive = true };
        db.BACCommittees!.AddRange(bac1, bac5);
        db.BACAppointments!.AddRange(
            new BACAppointment { Id = Guid.NewGuid(), TenantId = tenantId, BACCommitteeId = bac1.Id, OfficialName = "CHAIR BAC I", AppointmentRole = BACAppointmentRole.Chairperson, AppointmentOrderNumber = "SO-1", AppointmentDate = new DateOnly(2026, 1, 1), AppointingAuthority = "HoPE", EffectiveFrom = new DateOnly(2026, 1, 1), Status = BACAppointmentStatus.Active, ActivatedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) },
            new BACAppointment { Id = Guid.NewGuid(), TenantId = tenantId, BACCommitteeId = bac5.Id, OfficialName = "CHAIR BAC V", AppointmentRole = BACAppointmentRole.Chairperson, AppointmentOrderNumber = "SO-5", AppointmentDate = new DateOnly(2026, 1, 1), AppointingAuthority = "HoPE", EffectiveFrom = new DateOnly(2026, 1, 1), Status = BACAppointmentStatus.Active, ActivatedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) }
        );

        var project = new ProcurementProject { Id = Guid.NewGuid(), TenantId = tenantId, Title = "MultiRes", BACCommitteeId = bac1.Id, Status = "Returned" };
        var res1Approved = new BACResolution { Id = Guid.NewGuid(), TenantId = tenantId, ProcurementProjectId = project.Id, BACCommitteeId = bac1.Id, ResolutionNumber = "RES-1", DateResolved = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc), Status = "Submitted" };
        var res2Draft = new BACResolution { Id = Guid.NewGuid(), TenantId = tenantId, ProcurementProjectId = project.Id, BACCommitteeId = bac5.Id, ResolutionNumber = "RES-2", DateResolved = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc), Status = "Draft" };
        db.ProcurementProjects!.Add(project);
        db.BACResolutions!.AddRange(res1Approved, res2Draft);
        await db.SaveChangesAsync();

        var resolver = CreateResolver(uow);
        var currentUser = CreateCurrentUser(Guid.NewGuid().ToString(), "Approver");

        // Committee reassignment rejected while RES-1 is Submitted
        var updateHandler = new UpdateProcurementProjectCommandHandler(uow, resolver, tenantMock.Object, currentUser.Object);
        var blockedUpdate = await updateHandler.Handle(
            new UpdateProcurementProjectCommand { Id = project.Id, UpdateRequest = new UpdateProcurementProjectRequest { BACCommitteeId = bac5.Id } },
            CancellationToken.None);
        blockedUpdate.Succeeded.Should().BeFalse();
        blockedUpdate.Message.Should().Contain("Submitted");

        // Lock RES-1 on BAC-I
        var approveResHandler = new ApproveBACResolutionCommandHandler(uow, tenantMock.Object, currentUser.Object, resolver, NullLogger<ApproveBACResolutionCommandHandler>.Instance);
        await approveResHandler.Handle(new ApproveBACResolutionCommand(res1Approved.Id), CancellationToken.None);
        var originalLockedJson = (await db.BACResolutions!.FirstAsync(r => r.Id == res1Approved.Id)).SignatoriesSnapshotJson;

        // Now project is Returned and RES-1 is Approved; reassigning project to BAC-V succeeds with audit event and leaves RES-1 untouched
        var allowedUpdate = await updateHandler.Handle(
            new UpdateProcurementProjectCommand { Id = project.Id, UpdateRequest = new UpdateProcurementProjectRequest { BACCommitteeId = bac5.Id } },
            CancellationToken.None);
        allowedUpdate.Succeeded.Should().BeTrue();
        (await db.ProcurementProjectApprovalEvents!.AnyAsync(e => e.Action == "CommitteeReassigned")).Should().BeTrue();

        // Approve project via legacy ApproveProcurementProjectCommandHandler -> does NOT auto-approve Draft RES-2, never touches locked RES-1
        var storageMock = new Mock<IFileStorageService>();
        storageMock.Setup(s => s.PromoteFileAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(("perm/doc.pdf", "doc.pdf"));
        var approveProjHandler = new ApproveProcurementProjectCommandHandler(uow, storageMock.Object, currentUser.Object, null, resolver);
        var projApproveResult = await approveProjHandler.Handle(
            new ApproveProcurementProjectCommand { ProjectId = project.Id, Request = new ApproveProcurementProjectRequest { AttachmentFileId = Guid.NewGuid() } },
            CancellationToken.None);
        projApproveResult.Succeeded.Should().BeTrue();

        var reloadedRes1 = await db.BACResolutions!.FirstAsync(r => r.Id == res1Approved.Id);
        var reloadedRes2 = await db.BACResolutions!.FirstAsync(r => r.Id == res2Draft.Id);
        reloadedRes1.SignatoriesSnapshotJson.Should().Be(originalLockedJson);
        reloadedRes1.BACCommitteeId.Should().Be(bac1.Id);
        // B0.6.1-H1: Draft RES-2 must remain Draft & unlocked (zero Submitted resolutions -> no automatic resolution approval)
        reloadedRes2.Status.Should().Be("Draft");
        reloadedRes2.IsSignatoriesLocked.Should().BeFalse();
    }

    // ── 7. B0.6.1b: 3-Resolution Isolation (001 Approved, 002 Submitted, 003 Draft), Multiple Submitted Fail-Closed, Missing Resolver, Snapshot Rendering ──

    [Fact]
    public async Task ThreeResolutionScenario_ProjectApprove_ApprovesOnlySubmitted002_Leaves001And003Untouched()
    {
        var (db, uow, _, tenantId) = CreateContext();
        var bac1 = new BACCommittee { Id = Guid.NewGuid(), TenantId = tenantId, Name = "BAC I", Code = "BAC-I", CommitteeType = BACCommitteeType.BAC, IsActive = true };
        db.BACCommittees!.Add(bac1);
        db.BACAppointments!.Add(new BACAppointment { Id = Guid.NewGuid(), TenantId = tenantId, BACCommitteeId = bac1.Id, OfficialName = "CHAIR BAC I", AppointmentRole = BACAppointmentRole.Chairperson, AppointmentOrderNumber = "SO-1", AppointmentDate = new DateOnly(2026, 1, 1), AppointingAuthority = "HoPE", EffectiveFrom = new DateOnly(2026, 1, 1), Status = BACAppointmentStatus.Active, ActivatedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) });

        var project = new ProcurementProject { Id = Guid.NewGuid(), TenantId = tenantId, Title = "ThreeResProj", BACCommitteeId = bac1.Id, Status = "Submitted" };
        var res001Approved = new BACResolution
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ProcurementProjectId = project.Id,
            BACCommitteeId = bac1.Id,
            ResolutionType = "Recommend Mode of Procurement",
            ResolutionNumber = "RES-001",
            DateResolved = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc),
            Status = "Approved",
            SignatoriesSnapshotJson = "{\"schemaVersion\":1,\"committeeCode\":\"BAC-I\",\"bacMembers\":[{\"fullName\":\"ORIGINAL 001 CHAIR\"}]}",
            SignatoriesLockedAtUtc = new DateTime(2026, 2, 2, 0, 0, 0, DateTimeKind.Utc),
            SignatoriesLockedBy = "Original HoPE"
        };
        var res002Submitted = new BACResolution
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ProcurementProjectId = project.Id,
            BACCommitteeId = bac1.Id,
            ResolutionType = "award-recommendation",
            ResolutionNumber = "RES-002",
            DateResolved = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc),
            Status = "Submitted"
        };
        var res003Draft = new BACResolution
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ProcurementProjectId = project.Id,
            BACCommitteeId = bac1.Id,
            ResolutionType = "supplemental",
            ResolutionNumber = "RES-003",
            DateResolved = new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
            Status = "Draft"
        };
        db.ProcurementProjects!.Add(project);
        db.BACResolutions!.AddRange(res001Approved, res002Submitted, res003Draft);
        await db.SaveChangesAsync();

        var resolver = CreateResolver(uow);
        var currentUser = CreateCurrentUser(Guid.NewGuid().ToString(), "Approver");
        var storageMock = new Mock<IFileStorageService>();
        storageMock.Setup(s => s.PromoteFileAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(("perm/doc.pdf", "doc.pdf"));

        var handler = new ApproveProcurementProjectCommandHandler(uow, storageMock.Object, currentUser.Object, null, resolver);
        var result = await handler.Handle(
            new ApproveProcurementProjectCommand { ProjectId = project.Id, Request = new ApproveProcurementProjectRequest { AttachmentFileId = Guid.NewGuid() } },
            CancellationToken.None);
        result.Succeeded.Should().BeTrue();

        var r1 = await db.BACResolutions!.FirstAsync(r => r.Id == res001Approved.Id);
        var r2 = await db.BACResolutions!.FirstAsync(r => r.Id == res002Submitted.Id);
        var r3 = await db.BACResolutions!.FirstAsync(r => r.Id == res003Draft.Id);

        // 001 unchanged
        r1.Status.Should().Be("Approved");
        r1.SignatoriesLockedBy.Should().Be("Original HoPE");
        r1.SignatoriesSnapshotJson.Should().Contain("ORIGINAL 001 CHAIR");

        // 002 approved and locked
        r2.Status.Should().Be("Approved");
        r2.IsSignatoriesLocked.Should().BeTrue();
        r2.SignatoriesSnapshotJson.Should().Contain("CHAIR BAC I");

        // 003 untouched Draft
        r3.Status.Should().Be("Draft");
        r3.IsSignatoriesLocked.Should().BeFalse();
    }

    [Fact]
    public async Task MultipleSubmittedResolutions_FailClosedWithoutExplicitResolutionId_AndMissingResolverCannotApprove()
    {
        var (db, uow, _, tenantId) = CreateContext();
        var bac1 = new BACCommittee { Id = Guid.NewGuid(), TenantId = tenantId, Name = "BAC I", Code = "BAC-I", CommitteeType = BACCommitteeType.BAC, IsActive = true };
        db.BACCommittees!.Add(bac1);
        db.BACAppointments!.Add(new BACAppointment { Id = Guid.NewGuid(), TenantId = tenantId, BACCommitteeId = bac1.Id, OfficialName = "CHAIR BAC I", AppointmentRole = BACAppointmentRole.Chairperson, AppointmentOrderNumber = "SO-1", AppointmentDate = new DateOnly(2026, 1, 1), AppointingAuthority = "HoPE", EffectiveFrom = new DateOnly(2026, 1, 1), Status = BACAppointmentStatus.Active, ActivatedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) });

        var project = new ProcurementProject { Id = Guid.NewGuid(), TenantId = tenantId, Title = "MultiSub", BACCommitteeId = bac1.Id, Status = "Submitted" };
        var subA = new BACResolution { Id = Guid.NewGuid(), TenantId = tenantId, ProcurementProjectId = project.Id, BACCommitteeId = bac1.Id, ResolutionNumber = "RES-A", DateResolved = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc), Status = "Submitted" };
        var subB = new BACResolution { Id = Guid.NewGuid(), TenantId = tenantId, ProcurementProjectId = project.Id, BACCommitteeId = bac1.Id, ResolutionNumber = "RES-B", DateResolved = new DateTime(2026, 5, 2, 0, 0, 0, DateTimeKind.Utc), Status = "Submitted" };
        db.ProcurementProjects!.Add(project);
        db.BACResolutions!.AddRange(subA, subB);
        await db.SaveChangesAsync();

        var resolver = CreateResolver(uow);
        var currentUser = CreateCurrentUser(Guid.NewGuid().ToString(), "Approver");
        var storageMock = new Mock<IFileStorageService>();
        storageMock.Setup(s => s.PromoteFileAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(("perm/doc.pdf", "doc.pdf"));

        // 1. Multiple Submitted resolutions without ResolutionId -> ApproveProcurementProject fails closed
        var approveProjHandler = new ApproveProcurementProjectCommandHandler(uow, storageMock.Object, currentUser.Object, null, resolver);
        var multiFail = await approveProjHandler.Handle(
            new ApproveProcurementProjectCommand { ProjectId = project.Id, Request = new ApproveProcurementProjectRequest { AttachmentFileId = Guid.NewGuid() } },
            CancellationToken.None);
        multiFail.Succeeded.Should().BeFalse();
        multiFail.Message.Should().Contain("Multiple Submitted BAC Resolutions");

        // 2. Multiple Submitted resolutions without ResolutionId -> UpdateProcurementProjectStatus fails closed
        var statusHandler = new UpdateProcurementProjectStatusCommandHandler(uow, resolver, currentUser.Object);
        var statusMultiFail = await statusHandler.Handle(
            new UpdateProcurementProjectStatusCommand { Id = project.Id, StatusRequest = new UpdateProcurementProjectStatusRequest { Status = "Approved" } },
            CancellationToken.None);
        statusMultiFail.Succeeded.Should().BeFalse();
        statusMultiFail.Message.Should().Contain("Multiple Submitted BAC Resolutions");

        // 3. B0.6.1-M1: Missing signatoryResolver throws InvalidOperationException rather than silently approving
        var approveNoResolver = new ApproveProcurementProjectCommandHandler(uow, storageMock.Object, currentUser.Object, null, signatoryResolver: null);
        await Assert.ThrowsAsync<InvalidOperationException>(() => approveNoResolver.Handle(
            new ApproveProcurementProjectCommand { ProjectId = project.Id, Request = new ApproveProcurementProjectRequest { AttachmentFileId = Guid.NewGuid(), ResolutionId = subA.Id } },
            CancellationToken.None));

        var statusNoResolver = new UpdateProcurementProjectStatusCommandHandler(uow, signatoryResolver: null, currentUser.Object);
        await Assert.ThrowsAsync<InvalidOperationException>(() => statusNoResolver.Handle(
            new UpdateProcurementProjectStatusCommand { Id = project.Id, StatusRequest = new UpdateProcurementProjectStatusRequest { Status = "Approved", ResolutionId = subA.Id } },
            CancellationToken.None));

        // 4. Explicit ResolutionId approves ONLY subA and leaves subB Submitted
        var explicitResult = await statusHandler.Handle(
            new UpdateProcurementProjectStatusCommand { Id = project.Id, StatusRequest = new UpdateProcurementProjectStatusRequest { Status = "Approved", ResolutionId = subA.Id } },
            CancellationToken.None);
        explicitResult.Succeeded.Should().BeTrue();
        (await db.BACResolutions!.FirstAsync(r => r.Id == subA.Id)).IsSignatoriesLocked.Should().BeTrue();
        (await db.BACResolutions!.FirstAsync(r => r.Id == subB.Id)).Status.Should().Be("Submitted");
    }

    [Fact]
    public async Task GenerateBacResolutionDocument_UsesLockedSnapshotRepresentativePositions()
    {
        var (db, uow, _, tenantId) = CreateContext();
        var project = new ProcurementProject { Id = Guid.NewGuid(), TenantId = tenantId, Title = "SnapPosProj", Status = "Approved" };
        var lockedSnapshotJson = System.Text.Json.JsonSerializer.Serialize(new BacResolutionSignatorySnapshot
        {
            SchemaVersion = 1,
            SourceMode = BacResolutionSignatorySourceMode.Appointments,
            CommitteeCode = "BAC-I",
            CommitteeName = "Bids and Awards Committee I",
            ResolvedAsOfDate = new DateOnly(2026, 4, 10),
            EndUserRepName = "DR. CUSTOM ENDUSER",
            EndUserRepPosition = "Dean, College of Science (End-User Rep)",
            TechRepName = "ENGR. CUSTOM TECHREP",
            TechRepPosition = "Director, ICT Office (Technical Rep)",
            HeadOfAgencyName = "ATTY. DIONEL O. ALBINA",
            HeadOfAgencyTitle = "CHANCELLOR, USTP - CDO",
            BacMembers =
            [
                new BacResolutionSignatoryEntry { FullName = "ATTY. JONATHAN S. OCHE", RoleLabel = "BAC I Chairperson", Order = 1 }
            ],
            LockedAtUtc = DateTime.UtcNow,
            LockedBy = "HoPE"
        }, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });

        var res = new BACResolution
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ProcurementProjectId = project.Id,
            ResolutionNumber = "SNAP-POS-001",
            ResolutionType = "Recommend Mode of Procurement",
            DateResolved = new DateTime(2026, 4, 10, 0, 0, 0, DateTimeKind.Utc),
            Status = "Approved",
            SignatoriesSnapshotJson = lockedSnapshotJson,
            SignatoriesLockedAtUtc = DateTime.UtcNow,
            SignatoriesLockedBy = "HoPE"
        };
        db.ProcurementProjects!.Add(project);
        db.BACResolutions!.Add(res);
        await db.SaveChangesAsync();

        BacResolutionDataDto? capturedDto = null;
        var rendererMock = new Mock<IDocumentRendererService>();
        rendererMock
            .Setup(r => r.RenderAsync(It.IsAny<BacResolutionDataDto>(), DocumentType.BacResolution, ExportFormat.Pdf, It.IsAny<CancellationToken>()))
            .Callback<BacResolutionDataDto, DocumentType, ExportFormat, CancellationToken>((dto, _, _, _) => capturedDto = dto)
            .ReturnsAsync([0x25, 0x50, 0x44, 0x46]);

        var docStorageMock = new Mock<IDocumentStorageService>();
        docStorageMock.Setup(s => s.SaveAsync(It.IsAny<byte[]>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync("docs/snap.pdf");

        var config = new ConfigurationBuilder().Build();
        var resolver = CreateResolver(uow);
        var handler = new GenerateBacResolutionDocumentCommandHandler(uow, rendererMock.Object, docStorageMock.Object, config, resolver);

        var genResult = await handler.Handle(
            new GenerateBacResolutionDocumentCommand { BacResolutionId = res.Id, Format = ExportFormat.Pdf, GeneratedBy = "Tester" },
            CancellationToken.None);
        genResult.Succeeded.Should().BeTrue();
        capturedDto.Should().NotBeNull();
        capturedDto!.EndUserRepName.Should().Be("DR. CUSTOM ENDUSER");
        capturedDto.EndUserRepPosition.Should().Be("Dean, College of Science (End-User Rep)");
        capturedDto.TechRepName.Should().Be("ENGR. CUSTOM TECHREP");
        capturedDto.TechRepPosition.Should().Be("Director, ICT Office (Technical Rep)");
        capturedDto.CommitteeName.Should().Be("Bids and Awards Committee I");
    }

    // ── 7. Safeguard D (PDF Renderer) & Safeguard B (Controller Authorization) ──

    [Fact]
    public async Task PdfRenderer_PreservesRomanNumerals_DoesNotSuppressCulturaOrUstp_AndIsolatesHeading()
    {
        QuestPDF.Settings.License = LicenseType.Community;

        BacResolutionPdfRenderer.BacSignatoryBlockHeading.Should().Be("Approved by:");
        BacResolutionPdfRenderer.FormatRole("BAC I Chairperson").Should().Be("BAC I CHAIRPERSON");
        BacResolutionPdfRenderer.FormatRole("BAC V Regular Member").Should().Be("BAC V REGULAR MEMBER");

        var renderer = new BacResolutionPdfRenderer();
        var pdfBytes = await renderer.RenderAsync(new BacResolutionDataDto
        {
            ProcuringEntityName = "University of Science and Technology of Southern Philippines",
            CommitteeCode = "BAC-V",
            CommitteeName = "Bids and Awards Committee V",
            ResolutionNumber = "IGP-MOP-2026-0003",
            DateResolved = new DateTime(2026, 7, 15),
            HeadOfAgencyName = "DR. AMBROSIO B. CULTURA II",
            HeadOfAgencyTitle = "PRESIDENT, USTP SYSTEM",
            BacMembers =
            [
                new BacMemberDto { FullName = "ATTY. MICHELLE MARAVILLOSA-BACARRA", Role = "BAC V Chairperson", Order = 1 }
            ]
        });

        pdfBytes.Should().NotBeNullOrEmpty();
        pdfBytes.Length.Should().BeGreaterThan(1000);
    }

    [Fact]
    public void BACResolutionsController_EnforcesAuthorizeAndBacManagePermission()
    {
        var controllerType = typeof(BACResolutionsController);
        controllerType.GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull();

        foreach (var methodName in new[] { nameof(BACResolutionsController.ApproveResolution), nameof(BACResolutionsController.GetSignatoriesPreview) })
        {
            var method = controllerType.GetMethod(methodName);
            method.Should().NotBeNull();
            var permAttr = method!.GetCustomAttribute<HasPermissionAttribute>();
            permAttr.Should().NotBeNull();
            permAttr!.Policy.Should().Contain(Permissions.Procurement.bacManage);
        }
    }

    // ── 9. Project-Specific Representatives: Assigned, Partial, Omitted, and Historical Snapshots ──

    [Fact]
    public async Task Representatives_BothAssigned_PreservedInSnapshotAndPdfBeforeBacMembers()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        var (db, uow, _, tenantId) = CreateContext();

        var committee = new BACCommittee
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Code = "BAC-I",
            Name = "Bids and Awards Committee I",
            CommitteeType = BACCommitteeType.BAC,
            IsActive = true
        };
        var chair = new BACAppointment
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            BACCommitteeId = committee.Id,
            OfficialName = "ATTY. JONATHAN S. OCHE",
            OfficialPosition = "BAC I Chairperson",
            AppointmentRole = BACAppointmentRole.Chairperson,
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            Status = BACAppointmentStatus.Active,
            ActivatedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        };
        var endUser = new ERPEZ.Domain.Entities.Planning.User
        {
            Id = Guid.NewGuid(),
            FirstName = "Juan",
            LastName = "Dela Cruz",
            Email = "juan@test.local"
        };
        var techUser = new ERPEZ.Domain.Entities.Planning.User
        {
            Id = Guid.NewGuid(),
            FirstName = "Maria",
            LastName = "Santos",
            Email = "maria@test.local"
        };
        var project = new ProcurementProject
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Title = "Both Reps Project",
            BACCommitteeId = committee.Id,
            EndUserRepresentativeId = endUser.Id,
            TechRepresentativeId = techUser.Id,
            Status = "Submitted"
        };
        var resolution = new BACResolution
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ProcurementProjectId = project.Id,
            BACCommitteeId = committee.Id,
            ResolutionNumber = "RES-BOTH-001",
            DateResolved = new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc),
            Status = "Submitted"
        };

        db.BACCommittees.Add(committee);
        db.BACAppointments.Add(chair);
        db.Users.AddRange(endUser, techUser);
        db.ProcurementProjects.Add(project);
        db.BACResolutions.Add(resolution);
        await db.SaveChangesAsync();

        var resolver = CreateResolver(uow);
        var resolved = await resolver.ResolveAsync(project, resolution);

        resolved.Snapshot.EndUserRepName.Should().Be("Juan Dela Cruz");
        resolved.Snapshot.EndUserRepPosition.Should().Be("Provisional Member, End-user Rep");
        resolved.Snapshot.TechRepName.Should().Be("Maria Santos");
        resolved.Snapshot.TechRepPosition.Should().Be("Provisional Member, Tech Rep");
        resolved.Snapshot.BacMembers.Should().ContainSingle(m => m.FullName == "ATTY. JONATHAN S. OCHE");

        var dto = new BacResolutionDataDto
        {
            ResolutionNumber = resolution.ResolutionNumber,
            OfficeName = "IT Office",
            EndUserRepName = resolved.Snapshot.EndUserRepName,
            EndUserRepPosition = resolved.Snapshot.EndUserRepPosition,
            TechRepName = resolved.Snapshot.TechRepName,
            TechRepPosition = resolved.Snapshot.TechRepPosition,
            BacMembers = [new BacMemberDto { FullName = "ATTY. JONATHAN S. OCHE", Role = "BAC I Chairperson", Order = 1 }]
        };

        BacResolutionPdfRenderer.ResolveEndUserDisplay(dto).Should().Be("JUAN DELA CRUZ");
        var pairs = BacResolutionPdfRenderer.BuildSignatoryPairs(dto);
        pairs.Select(p => p.Name).Should().Equal("Juan Dela Cruz", "Maria Santos", "ATTY. JONATHAN S. OCHE");

        var pdfBytes = await new BacResolutionPdfRenderer().RenderAsync(dto);
        pdfBytes.Length.Should().BeGreaterThan(1000);
    }

    [Fact]
    public async Task Representatives_OnlyEndUserAssigned_OmitsTechRepFromSnapshotAndPdf()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        var (db, uow, _, tenantId) = CreateContext();

        var committee = new BACCommittee { Id = Guid.NewGuid(), TenantId = tenantId, Code = "BAC-I", Name = "BAC I", CommitteeType = BACCommitteeType.BAC, IsActive = true };
        var chair = new BACAppointment
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            BACCommitteeId = committee.Id,
            OfficialName = "ATTY. JONATHAN S. OCHE",
            AppointmentRole = BACAppointmentRole.Chairperson,
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            Status = BACAppointmentStatus.Active,
            ActivatedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        };
        var endUser = new ERPEZ.Domain.Entities.Planning.User { Id = Guid.NewGuid(), FirstName = "Juan", LastName = "Dela Cruz", Email = "juan2@test.local" };
        var project = new ProcurementProject { Id = Guid.NewGuid(), TenantId = tenantId, Title = "EndUser Only", BACCommitteeId = committee.Id, EndUserRepresentativeId = endUser.Id, TechRepresentativeId = null, Status = "Submitted" };
        var resolution = new BACResolution { Id = Guid.NewGuid(), TenantId = tenantId, ProcurementProjectId = project.Id, BACCommitteeId = committee.Id, ResolutionNumber = "RES-EU-001", DateResolved = new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc), Status = "Submitted" };

        db.BACCommittees.Add(committee);
        db.BACAppointments.Add(chair);
        db.Users.Add(endUser);
        db.ProcurementProjects.Add(project);
        db.BACResolutions.Add(resolution);
        await db.SaveChangesAsync();

        var resolved = await CreateResolver(uow).ResolveAsync(project, resolution);
        resolved.Snapshot.EndUserRepName.Should().Be("Juan Dela Cruz");
        resolved.Snapshot.EndUserRepPosition.Should().Be("Provisional Member, End-user Rep");
        resolved.Snapshot.TechRepName.Should().BeEmpty();
        resolved.Snapshot.TechRepPosition.Should().BeEmpty();

        var dto = new BacResolutionDataDto
        {
            ResolutionNumber = resolution.ResolutionNumber,
            OfficeName = "IT Office",
            EndUserRepName = resolved.Snapshot.EndUserRepName,
            EndUserRepPosition = resolved.Snapshot.EndUserRepPosition,
            TechRepName = resolved.Snapshot.TechRepName,
            TechRepPosition = resolved.Snapshot.TechRepPosition,
            BacMembers = [new BacMemberDto { FullName = "ATTY. JONATHAN S. OCHE", Role = "BAC I Chairperson", Order = 1 }]
        };

        BacResolutionPdfRenderer.ResolveEndUserDisplay(dto).Should().Be("JUAN DELA CRUZ");
        var pairs = BacResolutionPdfRenderer.BuildSignatoryPairs(dto);
        pairs.Select(p => p.Name).Should().Equal("Juan Dela Cruz", "ATTY. JONATHAN S. OCHE");

        var pdfBytes = await new BacResolutionPdfRenderer().RenderAsync(dto);
        pdfBytes.Length.Should().BeGreaterThan(1000);
    }

    [Fact]
    public async Task Representatives_OnlyTechAssigned_OmitsEndUserRepAndFallsBackToOfficeName()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        var (db, uow, _, tenantId) = CreateContext();

        var committee = new BACCommittee { Id = Guid.NewGuid(), TenantId = tenantId, Code = "BAC-I", Name = "BAC I", CommitteeType = BACCommitteeType.BAC, IsActive = true };
        var chair = new BACAppointment
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            BACCommitteeId = committee.Id,
            OfficialName = "ATTY. JONATHAN S. OCHE",
            AppointmentRole = BACAppointmentRole.Chairperson,
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            Status = BACAppointmentStatus.Active,
            ActivatedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        };
        var techUser = new ERPEZ.Domain.Entities.Planning.User { Id = Guid.NewGuid(), FirstName = "Maria", LastName = "Santos", Email = "maria2@test.local" };
        var project = new ProcurementProject { Id = Guid.NewGuid(), TenantId = tenantId, Title = "Tech Only", BACCommitteeId = committee.Id, EndUserRepresentativeId = null, TechRepresentativeId = techUser.Id, Status = "Submitted" };
        var resolution = new BACResolution { Id = Guid.NewGuid(), TenantId = tenantId, ProcurementProjectId = project.Id, BACCommitteeId = committee.Id, ResolutionNumber = "RES-TECH-001", DateResolved = new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc), Status = "Submitted" };

        db.BACCommittees.Add(committee);
        db.BACAppointments.Add(chair);
        db.Users.Add(techUser);
        db.ProcurementProjects.Add(project);
        db.BACResolutions.Add(resolution);
        await db.SaveChangesAsync();

        var resolved = await CreateResolver(uow).ResolveAsync(project, resolution);
        resolved.Snapshot.EndUserRepName.Should().BeEmpty();
        resolved.Snapshot.EndUserRepPosition.Should().BeEmpty();
        resolved.Snapshot.TechRepName.Should().Be("Maria Santos");
        resolved.Snapshot.TechRepPosition.Should().Be("Provisional Member, Tech Rep");

        var dto = new BacResolutionDataDto
        {
            ResolutionNumber = resolution.ResolutionNumber,
            OfficeName = "Innovation and Technology Solutions Division",
            EndUserRepName = resolved.Snapshot.EndUserRepName,
            EndUserRepPosition = resolved.Snapshot.EndUserRepPosition,
            TechRepName = resolved.Snapshot.TechRepName,
            TechRepPosition = resolved.Snapshot.TechRepPosition,
            BacMembers = [new BacMemberDto { FullName = "ATTY. JONATHAN S. OCHE", Role = "BAC I Chairperson", Order = 1 }]
        };

        BacResolutionPdfRenderer.ResolveEndUserDisplay(dto).Should().Be("INNOVATION AND TECHNOLOGY SOLUTIONS DIVISION");
        var pairs = BacResolutionPdfRenderer.BuildSignatoryPairs(dto);
        pairs.Select(p => p.Name).Should().Equal("Maria Santos", "ATTY. JONATHAN S. OCHE");

        var pdfBytes = await new BacResolutionPdfRenderer().RenderAsync(dto);
        pdfBytes.Length.Should().BeGreaterThan(1000);
    }

    [Fact]
    public async Task Representatives_NeitherAssigned_OmitsBothFromSignatoriesAndPreservesBacOrder()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        var (db, uow, _, tenantId) = CreateContext();

        var committee = new BACCommittee { Id = Guid.NewGuid(), TenantId = tenantId, Code = "BAC-I", Name = "BAC I", CommitteeType = BACCommitteeType.BAC, IsActive = true };
        var member = new BACAppointment
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            BACCommitteeId = committee.Id,
            OfficialName = "DR. ISMAEL N. TALILI",
            AppointmentRole = BACAppointmentRole.RegularMember,
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            Status = BACAppointmentStatus.Active,
            ActivatedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        };
        var viceChair = new BACAppointment
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            BACCommitteeId = committee.Id,
            OfficialName = "ATTY. NIVRA LYN K. EMPIALES",
            AppointmentRole = BACAppointmentRole.ViceChairperson,
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            Status = BACAppointmentStatus.Active,
            ActivatedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        };
        var chair = new BACAppointment
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            BACCommitteeId = committee.Id,
            OfficialName = "ATTY. JONATHAN S. OCHE",
            AppointmentRole = BACAppointmentRole.Chairperson,
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            Status = BACAppointmentStatus.Active,
            ActivatedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        };
        var project = new ProcurementProject { Id = Guid.NewGuid(), TenantId = tenantId, Title = "No Reps", BACCommitteeId = committee.Id, EndUserRepresentativeId = null, TechRepresentativeId = null, Status = "Submitted" };
        var resolution = new BACResolution { Id = Guid.NewGuid(), TenantId = tenantId, ProcurementProjectId = project.Id, BACCommitteeId = committee.Id, ResolutionNumber = "RES-NONE-001", DateResolved = new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc), Status = "Submitted" };

        db.BACCommittees.Add(committee);
        db.BACAppointments.AddRange(chair, viceChair, member);
        db.ProcurementProjects.Add(project);
        db.BACResolutions.Add(resolution);
        await db.SaveChangesAsync();

        var resolved = await CreateResolver(uow).ResolveAsync(project, resolution);
        resolved.Snapshot.EndUserRepName.Should().BeEmpty();
        resolved.Snapshot.EndUserRepPosition.Should().BeEmpty();
        resolved.Snapshot.TechRepName.Should().BeEmpty();
        resolved.Snapshot.TechRepPosition.Should().BeEmpty();
        resolved.Snapshot.BacMembers.Select(m => m.FullName).Should().Equal(
            "DR. ISMAEL N. TALILI",
            "ATTY. NIVRA LYN K. EMPIALES",
            "ATTY. JONATHAN S. OCHE");

        var dto = new BacResolutionDataDto
        {
            ResolutionNumber = resolution.ResolutionNumber,
            OfficeName = "General Services Office",
            EndUserRepName = resolved.Snapshot.EndUserRepName,
            EndUserRepPosition = resolved.Snapshot.EndUserRepPosition,
            TechRepName = resolved.Snapshot.TechRepName,
            TechRepPosition = resolved.Snapshot.TechRepPosition,
            BacMembers = resolved.Snapshot.BacMembers.Select(m => new BacMemberDto
            {
                FullName = m.FullName,
                Position = m.Position,
                Role = m.RoleLabel,
                Order = m.Order
            }).ToList()
        };

        BacResolutionPdfRenderer.ResolveEndUserDisplay(dto).Should().Be("GENERAL SERVICES OFFICE");
        var pairs = BacResolutionPdfRenderer.BuildSignatoryPairs(dto);
        pairs.Select(p => p.Name).Should().Equal(
            "DR. ISMAEL N. TALILI",
            "ATTY. NIVRA LYN K. EMPIALES",
            "ATTY. JONATHAN S. OCHE");

        var pdfBytes = await new BacResolutionPdfRenderer().RenderAsync(dto);
        pdfBytes.Length.Should().BeGreaterThan(1000);
    }

    [Fact]
    public async Task Representatives_ExistingApprovedSnapshotWithHistoricalPlaceholders_IsPreservedUnmodified()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        var (_, uow, _, tenantId) = CreateContext();

        const string historicalSnapshotJson = """
            {"schemaVersion":1,"sourceMode":1,"committeeCode":"BAC-I","committeeName":"Bids and Awards Committee I","resolvedAsOfDate":"2026-06-15","endUserRepName":"Provisional Member, End-user Rep","endUserRepPosition":"Provisional Member, End-user Rep","techRepName":"Provisional Member, Tech Rep","techRepPosition":"Provisional Member, Tech Rep","bacMembers":[{"fullName":"ATTY. JONATHAN S. OCHE","position":"BAC I Chairperson","roleLabel":"BAC I Chairperson","appointmentRole":"Chairperson","order":1}],"headOfAgencyName":"DR. HOPE","headOfAgencyTitle":"HEAD OF THE PROCURING ENTITY","lockedAtUtc":"2026-06-15T10:00:00Z","lockedBy":"DR. HOPE"}
            """;

        var project = new ProcurementProject
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Title = "Historical Approved Project",
            EndUserRepresentativeId = null,
            TechRepresentativeId = null,
            Status = "Approved"
        };
        var resolution = new BACResolution
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ProcurementProjectId = project.Id,
            ResolutionNumber = "RES-HIST-001",
            DateResolved = new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc),
            Status = "Approved",
            SignatoriesSnapshotJson = historicalSnapshotJson,
            SignatoriesLockedAtUtc = new DateTime(2026, 6, 15, 10, 0, 0, DateTimeKind.Utc),
            SignatoriesLockedBy = "DR. HOPE"
        };

        var resolved = await CreateResolver(uow).ResolveAsync(project, resolution);
        resolved.Snapshot.SourceMode.Should().Be(BacResolutionSignatorySourceMode.Snapshot);
        resolved.Snapshot.EndUserRepName.Should().Be("Provisional Member, End-user Rep");
        resolved.Snapshot.TechRepName.Should().Be("Provisional Member, Tech Rep");
        resolution.SignatoriesSnapshotJson.Should().Be(historicalSnapshotJson);

        var dto = new BacResolutionDataDto
        {
            ResolutionNumber = resolution.ResolutionNumber,
            OfficeName = "IT Office",
            EndUserRepName = resolved.Snapshot.EndUserRepName,
            EndUserRepPosition = resolved.Snapshot.EndUserRepPosition,
            TechRepName = resolved.Snapshot.TechRepName,
            TechRepPosition = resolved.Snapshot.TechRepPosition,
            BacMembers = [new BacMemberDto { FullName = "ATTY. JONATHAN S. OCHE", Role = "BAC I Chairperson", Order = 1 }]
        };

        var pairs = BacResolutionPdfRenderer.BuildSignatoryPairs(dto);
        pairs.Select(p => p.Name).Should().Equal(
            "Provisional Member, End-user Rep",
            "Provisional Member, Tech Rep",
            "ATTY. JONATHAN S. OCHE");

        var pdfBytes = await new BacResolutionPdfRenderer().RenderAsync(dto);
        pdfBytes.Length.Should().BeGreaterThan(1000);
    }
}

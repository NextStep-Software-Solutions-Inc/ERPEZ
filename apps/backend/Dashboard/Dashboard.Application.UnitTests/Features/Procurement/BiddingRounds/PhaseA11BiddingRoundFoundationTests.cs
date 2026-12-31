using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Features.Planning.APP.Commands.DeleteAPP;
using ERPEZ.Application.Features.Planning.APPItem.Commands.DeleteAPPItem;
using ERPEZ.Application.Features.Procurement.BiddingActivitySchedules.Commands.CreateBiddingActivitySchedule;
using ERPEZ.Application.Features.Procurement.BiddingActivitySchedules.Commands.DeleteBiddingActivitySchedule;
using ERPEZ.Application.Features.Procurement.BiddingActivitySchedules.Commands.UpdateBiddingActivitySchedule;
using ERPEZ.Application.Features.Procurement.BiddingSchedules.Commands.ConfirmBiddingSchedule;
using ERPEZ.Application.Features.Procurement.BiddingSchedules.Commands.GenerateBiddingSchedule;
using ERPEZ.Application.Features.Procurement.BiddingSchedules.Commands.RegenerateBiddingSchedule;
using ERPEZ.Application.Features.Procurement.BiddingSchedules.Commands.UpdateBiddingMilestone;
using ERPEZ.Application.Features.Procurement.Projects.Commands.CreateProcurementProject;
using ERPEZ.Domain.Entities.Planning;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Enums;
using ERPEZ.Infrastructure.Persistence;
using ERPEZ.Shared.Exceptions;
using ERPEZ.Shared.Interfaces;
using ERPEZ.Shared.Middlewares;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Moq;
using Sieve.Services;
using Xunit;

namespace Dashboard.Application.UnitTests.Features.Procurement.BiddingRounds;

/// <summary>
/// Phase A.1.1 — BiddingRound Foundation, Upstream Snapshot, Concurrency & Schedule Integrity Tests.
/// </summary>
public class PhaseA11BiddingRoundFoundationTests
{
    private readonly Guid tenantA = ApplicationDbContext.DefaultTestTenantId;
    private readonly Guid tenantB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    private static ApplicationDbContext CreateDb(string? dbName = null, Guid? tenantId = null)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(dbName ?? Guid.NewGuid().ToString())
            .Options;

        if (tenantId.HasValue)
        {
            var tenantCtx = new Mock<ITenantRequestContext>();
            tenantCtx.SetupGet(t => t.IsResolved).Returns(true);
            tenantCtx.SetupGet(t => t.TenantId).Returns(tenantId.Value);
            return new ApplicationDbContext(options, tenantCtx.Object);
        }

        return new ApplicationDbContext(options);
    }

    private static UnitOfWork CreateUow(ApplicationDbContext db)
    {
        var sp = new Mock<IServiceProvider>();
        sp.Setup(s => s.GetService(typeof(ISieveProcessor))).Returns(Mock.Of<ISieveProcessor>());
        return new UnitOfWork(db, sp.Object);
    }

    // ── 1 & 2 & 4 & 5: Dual Source Paths, Round 1 Creation, Snapshot Immutability ──

    [Fact]
    public async Task CreateProject_AppItemPath_CreatesRound1WithImmutableSnapshot_AndPrefersItemNameOverride()
    {
        using var db = CreateDb();
        var modeId = Guid.NewGuid();
        var fundId = Guid.NewGuid();
        var fyId = Guid.NewGuid();
        var officeId = Guid.NewGuid();
        var appId = Guid.NewGuid();
        var ppmpActId = Guid.NewGuid();
        var ppmpExpId = Guid.NewGuid();
        var ppmpItemId = Guid.NewGuid();
        var appItemId = Guid.NewGuid();

        db.FiscalYears!.Add(new FiscalYear { Id = fyId, TenantId = tenantA, Year = 2026 });
        db.Offices!.Add(new Office { Id = officeId, TenantId = tenantA, Name = "IT Office", Code = "ITO" });
        db.ProcurementModes!.Add(new ProcurementMode { Id = modeId, Name = "Competitive Bidding" });
        db.FundSources!.Add(new FundSource { Id = fundId, Name = "GAA 2026", Code = "GAA" });
        db.APPs!.Add(new APP { Id = appId, TenantId = tenantA, APPNumber = "APP-2026-001", Name = "Annual Plan", FiscalYearId = fyId, VersionNumber = 2, Status = StatusEnum.Approved });
        db.PPMPActivities!.Add(new PPMPActivity { Id = ppmpActId, TenantId = tenantA, PPMPId = Guid.NewGuid() });
        db.PPMPExpenditureItems!.Add(new PPMPExpenditureItem { Id = ppmpExpId, TenantId = tenantA, PPMPActivityId = ppmpActId });
        db.PPMPItems!.Add(new PPMPItem { Id = ppmpItemId, TenantId = tenantA, PPMPExpenditureItemId = ppmpExpId, ProcurementModeId = modeId, Name = "Original PPMP Name", UnitPrice = 100_000m, PlannedQuantity = 1 });
        db.APPItems!.Add(new APPItem
        {
            Id = appItemId,
            TenantId = tenantA,
            APPId = appId,
            OfficeId = officeId,
            PPMPItemId = ppmpItemId,
            ProcurementModeId = modeId,
            FundSourceId = fundId,
            ItemNameOverride = "Overridden Server Rack Title",
            GeneralDescription = "Supply and Delivery of Server Racks",
            EstimatedBudgetOverride = 500_000m
        });
        await db.SaveChangesAsync();

        var handler = new CreateProcurementProjectCommandHandler(CreateUow(db));
        var res = await handler.Handle(new CreateProcurementProjectCommand
        {
            SourceType = ProcurementProjectSourceType.APPItem,
            APPId = appId,
            APPItemId = appItemId,
            ResolutionNumber = "BAC-RES-A1-001",
            DateResolved = DateTime.UtcNow
        }, CancellationToken.None);

        res.Succeeded.Should().BeTrue(res.Message);

        var project = await db.ProcurementProjects!.Include(p => p.BiddingRounds).FirstAsync(p => p.Id == res.Data);
        project.Title.Should().Be("Overridden Server Rack Title");
        project.BiddingRounds.Should().ContainSingle();

        var round1 = project.BiddingRounds[0];
        round1.RoundNumber.Should().Be(1);
        round1.Status.Should().Be(BiddingRoundStatus.Draft);
        round1.SnapshotABC.Should().Be(500_000m);
        round1.SnapshotProcurementModeId.Should().Be(modeId);
        round1.SnapshotProcurementModeName.Should().Be("Competitive Bidding");
        round1.SnapshotFundSourceId.Should().Be(fundId);
        round1.SnapshotFundSourceName.Should().Be("GAA 2026");
        round1.SnapshotProcurementScope.Should().Be("Supply and Delivery of Server Racks");
        round1.SnapshotSourceType.Should().Be(ProcurementProjectSourceType.APPItem);
        round1.SnapshotSourceReference.Should().Be("APP-2026-001");
        round1.SnapshotSourceVersion.Should().Be("v2");

        // Mutating the upstream APPItem after project creation MUST NOT alter Round 1's snapshot
        var appItem = await db.APPItems!.FirstAsync(i => i.Id == appItemId);
        appItem.EstimatedBudgetOverride = 999_999m;
        appItem.GeneralDescription = "Mutated Scope";
        await db.SaveChangesAsync();

        var reloadedRound = await db.BiddingRounds!.AsNoTracking().FirstAsync(r => r.Id == round1.Id);
        reloadedRound.SnapshotABC.Should().Be(500_000m);
        reloadedRound.SnapshotProcurementScope.Should().Be("Supply and Delivery of Server Racks");
    }

    [Fact]
    public async Task CreateProject_ConsolidatedPrPath_CreatesRound1WithImmutableSnapshot()
    {
        using var db = CreateDb();
        var cprId = Guid.NewGuid();
        var modeId = Guid.NewGuid();

        db.ProcurementModes!.Add(new ProcurementMode { Id = modeId, Name = "Small Value Procurement" });
        db.ConsolidatedPRs!.Add(new ConsolidatedPR
        {
            Id = cprId,
            TenantId = tenantA,
            CPRNumber = "CPR-2026-010",
            Description = "Office Furniture Consolidation",
            Purpose = "Furnishing of Academic Building",
            TotalAmount = 320_000m,
            Status = StatusEnum.Approved
        });
        await db.SaveChangesAsync();

        var handler = new CreateProcurementProjectCommandHandler(CreateUow(db));
        var res = await handler.Handle(new CreateProcurementProjectCommand
        {
            SourceType = ProcurementProjectSourceType.ConsolidatedPR,
            ConsolidatedPRId = cprId,
            ResolutionNumber = "BAC-RES-CPR-001",
            DateResolved = DateTime.UtcNow
        }, CancellationToken.None);

        res.Succeeded.Should().BeTrue(res.Message);

        var round1 = await db.BiddingRounds!.FirstAsync(r => r.ProcurementProjectId == res.Data);
        round1.RoundNumber.Should().Be(1);
        round1.Status.Should().Be(BiddingRoundStatus.Draft);
        round1.SnapshotABC.Should().Be(320_000m);
        round1.SnapshotSourceType.Should().Be(ProcurementProjectSourceType.ConsolidatedPR);
        round1.SnapshotSourceReference.Should().Be("CPR-2026-010");
        round1.SnapshotProcurementScope.Should().Be("Furnishing of Academic Building");

        // Mutating the upstream ConsolidatedPR MUST NOT alter Round 1's snapshot
        var cpr = await db.ConsolidatedPRs!.FirstAsync(c => c.Id == cprId);
        cpr.TotalAmount = 888_000m;
        cpr.Purpose = "Mutated Purpose";
        await db.SaveChangesAsync();

        var reloadedRound = await db.BiddingRounds!.AsNoTracking().FirstAsync(r => r.Id == round1.Id);
        reloadedRound.SnapshotABC.Should().Be(320_000m);
        reloadedRound.SnapshotProcurementScope.Should().Be("Furnishing of Academic Building");
    }

    // ── 1: Round 1 Duplicate Prevention & 3: Tenant Isolation ──

    [Fact]
    public async Task EnsureRound1Async_IsIdempotent_AndDoesNotCreateDuplicateRound1()
    {
        using var db = CreateDb();
        var project = new ProcurementProject
        {
            Id = Guid.NewGuid(),
            TenantId = tenantA,
            Title = "Legacy Project Without Round",
            ABC = 150_000m,
            Status = "Draft"
        };
        db.ProcurementProjects!.Add(project);
        await db.SaveChangesAsync();

        var uow = CreateUow(db);
        var firstCall = await uow.BiddingRoundRepository.EnsureRound1Async(project);
        await uow.SaveChangesAsync();

        var secondCall = await uow.BiddingRoundRepository.EnsureRound1Async(project);
        await uow.SaveChangesAsync();

        firstCall.Id.Should().Be(secondCall.Id);
        (await db.BiddingRounds!.CountAsync(r => r.ProcurementProjectId == project.Id)).Should().Be(1);
    }

    [Fact]
    public async Task BiddingRound_TenantQueryFilter_IsolatesRoundsBetweenTenants()
    {
        var dbName = Guid.NewGuid().ToString();

        using (var dbA = CreateDb(dbName, tenantA))
        {
            var projA = new ProcurementProject { Id = Guid.NewGuid(), TenantId = tenantA, Title = "Tenant A Project", ABC = 100_000m, Status = "Draft" };
            dbA.ProcurementProjects!.Add(projA);
            dbA.BiddingRounds!.Add(BiddingRound.CreateRound1(projA.Id, tenantA, 100_000m, null, null, null, null, "Scope A", ProcurementProjectSourceType.APPItem, "APP-A", "v1"));
            await dbA.SaveChangesAsync();
        }

        using (var dbB = CreateDb(dbName, tenantB))
        {
            var visibleToB = await dbB.BiddingRounds!.ToListAsync();
            visibleToB.Should().BeEmpty("Tenant B must never see Tenant A's bidding rounds");
        }
    }

    // ── 6: EF Core xmin Concurrency & Composite Tenant FK Model Verification + 409 Handler ──

    [Fact]
    public async Task EfModel_ConfiguresXminRowVersion_CompositeTenantFKs_AndGlobalHandlerReturns409OnConcurrency()
    {
        using var db = CreateDb();
        var roundEntity = db.Model.FindEntityType(typeof(BiddingRound))!;

        // 1. PostgreSQL xmin shadow concurrency token (zero physical CLR property named xmin)
        typeof(BiddingRound).GetProperty("xmin").Should().BeNull();
        var xminProp = roundEntity.FindProperty("xmin");
        xminProp.Should().NotBeNull();
        xminProp!.ClrType.Should().Be(typeof(uint));
        xminProp.IsConcurrencyToken.Should().BeTrue();

        // 2. Composite alternate key & unique indexes
        roundEntity.GetKeys().Should().Contain(k =>
            k.Properties.Select(p => p.Name).SequenceEqual(new[] { "Id", "TenantId", "ProcurementProjectId" }));
        roundEntity.GetIndexes().Should().Contain(i => i.GetDatabaseName() == "UX_BiddingRounds_Tenant_Project_RoundNumber" && i.IsUnique);
        roundEntity.GetIndexes().Should().Contain(i => i.GetDatabaseName() == "UX_BiddingRounds_Tenant_Project_SingleOpenRound" && i.IsUnique);

        // 3. Composite tenant-safe FK on BiddingActivitySchedule -> BiddingRound
        var schedEntity = db.Model.FindEntityType(typeof(BiddingActivitySchedule))!;
        schedEntity.GetForeignKeys().Should().Contain(fk =>
            fk.PrincipalEntityType.ClrType == typeof(BiddingRound) &&
            fk.Properties.Select(p => p.Name).SequenceEqual(new[] { "BiddingRoundId", "TenantId", "ProcurementProjectId" }));

        // 4. GlobalExceptionHandler maps DbUpdateConcurrencyException to HTTP 409 Conflict
        var httpContext = new DefaultHttpContext();
        httpContext.Response.Body = new System.IO.MemoryStream();
        var exceptionHandler = new GlobalExceptionHandler();
        var handled = await exceptionHandler.TryHandleAsync(httpContext, new DbUpdateConcurrencyException("stale xmin"), CancellationToken.None);

        handled.Should().BeTrue();
        httpContext.Response.StatusCode.Should().Be(StatusCodes.Status409Conflict);
    }

    // ── 7 & 8: Schedule-to-Round Association & BidOpeningRecord Protection ──

    [Fact]
    public async Task ScheduleGeneration_LinksToRound1_ConfirmActivatesRound1_AndBidOpeningProtectsSchedules()
    {
        using var db = CreateDb();
        var projectId = Guid.NewGuid();
        var resolutionId = Guid.NewGuid();
        var actTypeId = Guid.NewGuid();

        db.ProcurementProjects!.Add(new ProcurementProject { Id = projectId, TenantId = tenantA, Title = "IT Equipment", ABC = 400_000m, Status = "Draft" });
        db.BACResolutions!.Add(new BACResolution { Id = resolutionId, TenantId = tenantA, ProcurementProjectId = projectId, ResolutionNumber = "RES-2026-01", Status = "Draft" });
        db.ProcurementActivityTypes!.Add(new ProcurementActivityType { Id = actTypeId, Name = "Opening of Bids", MilestoneKey = "bid_opening", DisplayOrder = 1, IsActive = true, IsArchived = false });
        await db.SaveChangesAsync();

        var uow = CreateUow(db);

        // Generate schedule -> creates/resolves Round 1 and links schedules to BiddingRoundId
        var genRes = await new GenerateBiddingScheduleCommandHandler(uow).Handle(
            new GenerateBiddingScheduleCommand(resolutionId, "RES-2026-01", "2026-05-01", "goods", "bac_sec"),
            CancellationToken.None);

        genRes.Succeeded.Should().BeTrue();
        genRes.Data!.BiddingRoundId.Should().NotBeNull();
        genRes.Data.RoundNumber.Should().Be(1);

        var schedule = await db.BiddingActivitySchedules!.FirstAsync(s => s.ProcurementProjectId == projectId);
        schedule.BiddingRoundId.Should().Be(genRes.Data.BiddingRoundId);

        // Attach a BidOpeningRecord to this schedule -> all destructive schedule mutations MUST be rejected
        db.BidOpeningRecords!.Add(new BidOpeningRecord
        {
            Id = Guid.NewGuid(),
            TenantId = tenantA,
            BiddingSubmissionId = Guid.NewGuid(),
            BiddingActivityScheduleId = schedule.Id,
            Envelope1Result = "Passed",
            OpenedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var delRes = await new DeleteBiddingActivityScheduleCommandHandler(uow).Handle(
            new DeleteBiddingActivityScheduleCommand(projectId, schedule.Id), CancellationToken.None);
        delRes.Succeeded.Should().BeFalse();
        delRes.Message.Should().Contain("Bid Opening");

        var regenRes = await new RegenerateBiddingScheduleCommandHandler(uow).Handle(
            new RegenerateBiddingScheduleCommand(resolutionId, "2026-05-10", "goods", "bac_sec"), CancellationToken.None);
        regenRes.Succeeded.Should().BeFalse();
        regenRes.Message.Should().Contain("Bid Opening");

        var milestoneUpdRes = await new UpdateBiddingMilestoneCommandHandler(uow).Handle(
            new UpdateBiddingMilestoneCommand(resolutionId, schedule.Id, "2026-05-12", null, "Reschedule justification text", "bac_sec"), CancellationToken.None);
        milestoneUpdRes.Succeeded.Should().BeFalse();
        milestoneUpdRes.Message.Should().Contain("Bid Opening");

        var actUpdRes = await new UpdateBiddingActivityScheduleCommandHandler(uow).Handle(
            new UpdateBiddingActivityScheduleCommand
            {
                ProjectId = projectId,
                ScheduleId = schedule.Id,
                ScheduleRequest = new UpdateBiddingActivityScheduleRequest
                {
                    ProcurementActivityTypeId = actTypeId,
                    StartDate = DateTime.UtcNow.AddDays(5),
                    EndDate = DateTime.UtcNow.AddDays(5),
                    Venue = "Hall B",
                    Status = "Pending"
                }
            }, CancellationToken.None);
        actUpdRes.Succeeded.Should().BeFalse();
        actUpdRes.Message.Should().Contain("Bid Opening");

        // Phase A.2.1 (Correction C): Confirming schedule updates schedule status ONLY;
        // BiddingRound activation (Draft -> Active) is a separate, explicit lifecycle transition.
        var confirmRes = await new ConfirmBiddingScheduleCommandHandler(uow).Handle(
            new ConfirmBiddingScheduleCommand(resolutionId, "bac_chair"), CancellationToken.None);
        confirmRes.Succeeded.Should().BeTrue();
        confirmRes.Data!.Status.Should().Be("confirmed");

        var updatedRound = await db.BiddingRounds!.FirstAsync(r => r.Id == genRes.Data.BiddingRoundId);
        updatedRound.Status.Should().Be(BiddingRoundStatus.Draft);
        updatedRound.ActivatedBy.Should().BeNull();
        updatedRound.ActivatedAtUtc.Should().BeNull();
    }

    // ── 9: Historical Source Deletion Protection ──

    [Theory]
    [InlineData("Completed")]
    [InlineData("Cancelled")]
    public async Task DeleteAppItem_AndDeleteApp_BlockedWhenReferencedByHistoricalProcurementProject(string projectStatus)
    {
        using var db = CreateDb();
        var appId = Guid.NewGuid();
        var appItemId = Guid.NewGuid();

        db.APPs!.Add(new APP { Id = appId, TenantId = tenantA, APPNumber = "APP-HIST-001", Status = StatusEnum.Draft });
        db.APPItems!.Add(new APPItem { Id = appItemId, TenantId = tenantA, APPId = appId, PPMPItemId = Guid.NewGuid() });
        db.ProcurementProjects!.Add(new ProcurementProject
        {
            Id = Guid.NewGuid(),
            TenantId = tenantA,
            Title = $"Historical {projectStatus} Project",
            SourceType = ProcurementProjectSourceType.APPItem,
            APPItemId = appItemId,
            Status = projectStatus
        });
        await db.SaveChangesAsync();

        var uow = CreateUow(db);

        await Assert.ThrowsAsync<ConflictException>(() =>
            new DeleteAPPItemCommandHandler(uow).Handle(new DeleteAPPItemCommand(appItemId), CancellationToken.None));

        await Assert.ThrowsAsync<ConflictException>(() =>
            new DeleteAPPCommandHandler(uow).Handle(new DeleteAPPCommand(appId), CancellationToken.None));
    }

    // ── 10 & 11: Status Transitions & Prevention of Round 2+ Creation ──

    [Fact]
    public void BiddingRound_StatusTransitions_AndRound2Prevention_EnforcePhaseA1Boundaries()
    {
        var projectId = Guid.NewGuid();
        var round = BiddingRound.CreateRound1(projectId, tenantA, 100_000m, null, null, null, null, "Scope", ProcurementProjectSourceType.APPItem, "APP-1", "v1");

        // Round 2+ creation MUST be rejected in Phase A.1
        Assert.Throws<InvalidOperationException>(() => BiddingRound.CreateSubsequentRound(projectId, 2));

        // Valid state-graph verification
        BiddingRound.IsValidTransition(BiddingRoundStatus.Draft, BiddingRoundStatus.Active).Should().BeTrue();
        BiddingRound.IsValidTransition(BiddingRoundStatus.Draft, BiddingRoundStatus.Cancelled).Should().BeTrue();
        BiddingRound.IsValidTransition(BiddingRoundStatus.Draft, BiddingRoundStatus.Awarded).Should().BeFalse();
        BiddingRound.IsValidTransition(BiddingRoundStatus.Draft, BiddingRoundStatus.Failed).Should().BeFalse();
        BiddingRound.IsValidTransition(BiddingRoundStatus.Active, BiddingRoundStatus.Awarded).Should().BeTrue();
        BiddingRound.IsValidTransition(BiddingRoundStatus.Active, BiddingRoundStatus.Failed).Should().BeTrue();
        BiddingRound.IsValidTransition(BiddingRoundStatus.Active, BiddingRoundStatus.Cancelled).Should().BeTrue();
        BiddingRound.IsValidTransition(BiddingRoundStatus.Active, BiddingRoundStatus.Draft).Should().BeFalse();
        BiddingRound.IsValidTransition(BiddingRoundStatus.Awarded, BiddingRoundStatus.Active).Should().BeFalse();
        BiddingRound.IsValidTransition(BiddingRoundStatus.Failed, BiddingRoundStatus.Active).Should().BeFalse();
        BiddingRound.IsValidTransition(BiddingRoundStatus.Cancelled, BiddingRoundStatus.Draft).Should().BeFalse();

        // Draft -> Active works in Phase A.1
        round.TransitionTo(BiddingRoundStatus.Active, "bac_chair");
        round.Status.Should().Be(BiddingRoundStatus.Active);

        // Terminal statutory outcomes are blocked by default in Phase A.1
        Assert.Throws<InvalidOperationException>(() => round.TransitionTo(BiddingRoundStatus.Failed, "bac_chair", "No bids"));
        Assert.Throws<InvalidOperationException>(() => round.TransitionTo(BiddingRoundStatus.Awarded, "hope", "Awarded"));
        Assert.Throws<InvalidOperationException>(() => round.TransitionTo(BiddingRoundStatus.Cancelled, "hope", "Cancelled"));

        // Invalid reverse transition Active -> Draft is always rejected
        Assert.Throws<InvalidOperationException>(() => round.TransitionTo(BiddingRoundStatus.Draft, "bac_chair", allowTerminalOutcomeTransitions: true));
    }

    // ── 12: Source Approval Gate Enforcement (APP & ConsolidatedPR) ──

    [Theory]
    [InlineData(StatusEnum.Draft)]
    [InlineData(StatusEnum.Submitted)]
    [InlineData(StatusEnum.Returned)]
    public async Task CreateProject_UnapprovedApp_IsRejectedWithoutCreatingProjectOrRound(StatusEnum appStatus)
    {
        using var db = CreateDb();
        var appId = Guid.NewGuid();
        var appItemId = Guid.NewGuid();

        db.APPs!.Add(new APP { Id = appId, TenantId = tenantA, APPNumber = "APP-UNAPPROVED-001", FiscalYearId = Guid.NewGuid(), Status = appStatus });
        await db.SaveChangesAsync();

        var handler = new CreateProcurementProjectCommandHandler(CreateUow(db));
        var res = await handler.Handle(new CreateProcurementProjectCommand
        {
            SourceType = ProcurementProjectSourceType.APPItem,
            APPId = appId,
            APPItemId = appItemId,
            ResolutionNumber = "BAC-RES-UNAPP-001",
            DateResolved = DateTime.UtcNow
        }, CancellationToken.None);

        res.Succeeded.Should().BeFalse();
        res.Message.Should().Contain("must be Approved");
        (await db.ProcurementProjects!.CountAsync()).Should().Be(0);
        (await db.BiddingRounds!.CountAsync()).Should().Be(0);
    }

    [Theory]
    [InlineData(StatusEnum.Draft)]
    [InlineData(StatusEnum.Submitted)]
    [InlineData(StatusEnum.Returned)]
    public async Task CreateProject_UnapprovedConsolidatedPr_IsRejectedWithoutCreatingProjectOrRound(StatusEnum cprStatus)
    {
        using var db = CreateDb();
        var cprId = Guid.NewGuid();

        db.ConsolidatedPRs!.Add(new ConsolidatedPR
        {
            Id = cprId,
            TenantId = tenantA,
            CPRNumber = "CPR-UNAPPROVED-001",
            TotalAmount = 100_000m,
            Status = cprStatus
        });
        await db.SaveChangesAsync();

        var handler = new CreateProcurementProjectCommandHandler(CreateUow(db));
        var res = await handler.Handle(new CreateProcurementProjectCommand
        {
            SourceType = ProcurementProjectSourceType.ConsolidatedPR,
            ConsolidatedPRId = cprId,
            ResolutionNumber = "BAC-RES-UNAPP-CPR-001",
            DateResolved = DateTime.UtcNow
        }, CancellationToken.None);

        res.Succeeded.Should().BeFalse();
        res.Message.Should().Contain("must be Approved");
        (await db.ProcurementProjects!.CountAsync()).Should().Be(0);
        (await db.BiddingRounds!.CountAsync()).Should().Be(0);
    }
}

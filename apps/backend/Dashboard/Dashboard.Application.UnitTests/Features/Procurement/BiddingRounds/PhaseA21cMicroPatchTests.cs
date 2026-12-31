using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dashboard.Application.UnitTests.Features.Procurement.BidEvaluations;
using Dashboard.Application.UnitTests.Features.Procurement.NoticeOfAwards;
using ERPEZ.Application.Features.Procurement.BidEvaluations.Commands.EvaluateProjectBids;
using ERPEZ.Application.Features.Procurement.BidEvaluations.Commands.SubmitBiddingPackage;
using ERPEZ.Application.Features.Procurement.BiddingActivitySchedules.Commands.UpdateBiddingActivitySchedule;
using ERPEZ.Application.Features.Procurement.BiddingRounds.Commands.ActivateBiddingRound;
using ERPEZ.Application.Features.Procurement.BiddingSchedules.Commands.ConfirmBiddingSchedule;
using ERPEZ.Application.Features.Procurement.BiddingSchedules.Commands.LockBiddingSchedule;
using ERPEZ.Application.Features.Procurement.BiddingSchedules.Commands.RegenerateBiddingSchedule;
using ERPEZ.Application.Features.Procurement.NoticeOfAwards.Queries.GetAvailableAwardBacResolutions;
using ERPEZ.Application.Features.Procurement.Projects.Commands.EvaluateSupplierApplication;
using ERPEZ.Application.Features.Procurement.SupplierPortal.Commands.SubmitPublicApplication;
using ERPEZ.Application.Features.Procurement.SupplierPortal.Commands.ValidatePublicApplication;
using ERPEZ.Application.Features.Procurement.SupplierPortal.Queries.GetBidNoticeDownloadUrl;
using ERPEZ.Application.Features.Procurement.SupplierPortal.Queries.GetPublicProjectDetail;
using ERPEZ.Application.Features.Procurement.SupplierPortal.Queries.GetPublicProjects;
using ERPEZ.Application.Interfaces;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Application.Options;
using ERPEZ.Application.Services;
using ERPEZ.Domain.Entities.Planning;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Enums;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Infrastructure.Persistence;
using ERPEZ.Infrastructure.Services;
using ERPEZ.Shared.Exceptions;
using ERPEZ.Shared.Interfaces;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace Dashboard.Application.UnitTests.Features.Procurement.BiddingRounds;

/// <summary>
/// Phase A.2.1c micro-patch regression tests covering NEW-1, NEW-2, NEW-3, NEW-4a/4b/4c,
/// and Gap 11 (BiddingDocument 1:N multi-round visibility + UpdateBiddingActivitySchedule isolation).
/// </summary>
public class PhaseA21cMicroPatchTests
{
    private readonly TestCurrentUserService currentUserService = new();

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private static ApplicationDbContext CreateDbWithTenant(string dbName, Guid? tenantId)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;
        var tenantCtx = new Mock<ITenantRequestContext>();
        tenantCtx.Setup(t => t.TenantId).Returns(tenantId);
        return new ApplicationDbContext(options, tenantCtx.Object);
    }

    // ── NEW-1: SubmitBiddingPackage deadline enforcement on fresh DbContext ──

    [Fact]
    public async Task NEW1_SubmitBiddingPackage_EnforcesDeadlineAndMissingOrWrongRoundSchedule_OnFreshDbContext()
    {
        var dbName = $"NEW1_SubmitDeadline_{Guid.NewGuid()}";
        var tenantId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var round1Id = Guid.NewGuid();
        var round2Id = Guid.NewGuid();
        var supplierBeforeId = Guid.NewGuid();
        var supplierAtId = Guid.NewGuid();
        var supplierAfterId = Guid.NewGuid();
        var actTypeId = Guid.NewGuid();
        var deadlineUtc = new DateTime(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);

        using (var seedDb = CreateDbWithTenant(dbName, tenantId))
        {
            seedDb.ProcurementActivityTypes!.Add(new ProcurementActivityType
            {
                Id = actTypeId,
                Name = "Submission & Opening of Bids",
                SystemRole = ProcurementActivitySystemRole.SubmissionOpeningOfBids,
                IsActive = true
            });
            seedDb.ProcurementProjects!.Add(new ProcurementProject
            {
                Id = projectId,
                TenantId = tenantId,
                Title = "Fresh Context Deadline Project",
                ABC = 500_000m,
                Status = "Posted"
            });
            seedDb.BiddingRounds!.AddRange(
                new BiddingRound { Id = round1Id, TenantId = tenantId, ProcurementProjectId = projectId, RoundNumber = 1, Status = BiddingRoundStatus.Active, SnapshotABC = 500_000m },
                new BiddingRound { Id = round2Id, TenantId = tenantId, ProcurementProjectId = projectId, RoundNumber = 2, Status = BiddingRoundStatus.Active, SnapshotABC = 500_000m });
            // Schedule exists ONLY for Round 1 (not Round 2)
            seedDb.BiddingActivitySchedules!.Add(new BiddingActivitySchedule
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                ProcurementProjectId = projectId,
                BiddingRoundId = round1Id,
                ProcurementActivityTypeId = actTypeId,
                StartDate = deadlineUtc.AddDays(-3),
                EndDate = deadlineUtc
            });
            seedDb.Suppliers!.AddRange(
                new Supplier { Id = supplierBeforeId, Name = "Supplier Before" },
                new Supplier { Id = supplierAtId, Name = "Supplier At" },
                new Supplier { Id = supplierAfterId, Name = "Supplier After" });
            await seedDb.SaveChangesAsync();
        }

        // 1. Before deadline on a FRESH DbContext (no navigation properties loaded) -> succeeds
        using (var db1 = CreateDbWithTenant(dbName, tenantId))
        {
            var handler = new SubmitBiddingPackageCommandHandler(
                NoticeOfAwardTestHelpers.CreateUnitOfWork(db1),
                currentUserService,
                timeProvider: new FixedTimeProvider(deadlineUtc.AddMinutes(-5)));

            var res = await handler.Handle(new SubmitBiddingPackageCommand
            {
                ProjectId = projectId,
                BiddingRoundId = round1Id,
                Request = new SubmitBiddingPackageRequest { SupplierId = supplierBeforeId, OriginalProposedAmount = 450_000m, BidSecurityType = "BSD" }
            }, CancellationToken.None);

            res.Succeeded.Should().BeTrue();
            var savedBefore = await db1.BiddingSubmissions!.FirstAsync(s => s.Id == res.Data);
            savedBefore.SubmittedAt.Should().Be(deadlineUtc.AddMinutes(-5));
        }

        // 2. Exactly AT deadline on a FRESH DbContext -> succeeds and records exact deadline timestamp
        using (var db2 = CreateDbWithTenant(dbName, tenantId))
        {
            var handler = new SubmitBiddingPackageCommandHandler(
                NoticeOfAwardTestHelpers.CreateUnitOfWork(db2),
                currentUserService,
                timeProvider: new FixedTimeProvider(deadlineUtc));

            var res = await handler.Handle(new SubmitBiddingPackageCommand
            {
                ProjectId = projectId,
                BiddingRoundId = round1Id,
                Request = new SubmitBiddingPackageRequest { SupplierId = supplierAtId, OriginalProposedAmount = 460_000m, BidSecurityType = "BSD" }
            }, CancellationToken.None);

            res.Succeeded.Should().BeTrue();
            var savedAt = await db2.BiddingSubmissions!.FirstAsync(s => s.Id == res.Data);
            savedAt.SubmittedAt.Should().Be(deadlineUtc);
        }

        // 3. After deadline (1 second past) on a FRESH DbContext -> ForbiddenException
        using (var db3 = CreateDbWithTenant(dbName, tenantId))
        {
            var handler = new SubmitBiddingPackageCommandHandler(
                NoticeOfAwardTestHelpers.CreateUnitOfWork(db3),
                currentUserService,
                timeProvider: new FixedTimeProvider(deadlineUtc.AddSeconds(1)));

            await FluentActions.Invoking(() => handler.Handle(new SubmitBiddingPackageCommand
            {
                ProjectId = projectId,
                BiddingRoundId = round1Id,
                Request = new SubmitBiddingPackageRequest { SupplierId = supplierAfterId, OriginalProposedAmount = 470_000m, BidSecurityType = "BSD" }
            }, CancellationToken.None)).Should().ThrowAsync<ForbiddenException>().WithMessage("*deadline*");
        }

        // 4. Wrong-round / missing schedule (Round 2 has no SubmissionOpeningOfBids schedule, only Round 1 does) -> ConflictException
        using (var db4 = CreateDbWithTenant(dbName, tenantId))
        {
            var handler = new SubmitBiddingPackageCommandHandler(
                NoticeOfAwardTestHelpers.CreateUnitOfWork(db4),
                currentUserService,
                timeProvider: new FixedTimeProvider(deadlineUtc.AddHours(-1)));

            await FluentActions.Invoking(() => handler.Handle(new SubmitBiddingPackageCommand
            {
                ProjectId = projectId,
                BiddingRoundId = round2Id,
                Request = new SubmitBiddingPackageRequest { SupplierId = supplierAfterId, OriginalProposedAmount = 470_000m, BidSecurityType = "BSD" }
            }, CancellationToken.None)).Should().ThrowAsync<ConflictException>().WithMessage("*schedule*");
        }
    }

    // ── NEW-2 + Gap 11 (BiddingDocument 1:N): Public portal consistency across listing, detail, validate, submit, and file upload ──

    [Fact]
    public async Task NEW2_And_Gap11_PublicPortal_EnforcesConsistentRoundPublication_AndBiddingDocument1ToNVisibility()
    {
        var dbName = $"NEW2_PortalConsistency_{Guid.NewGuid()}";
        var tenantId = Guid.NewGuid();
        var compModeId = Guid.NewGuid();
        var svpModeId = Guid.NewGuid();

        var r1CompatProjId = Guid.NewGuid();
        var r2ProjId = Guid.NewGuid();
        var draftOnlyProjId = Guid.NewGuid();
        var noRoundCompProjId = Guid.NewGuid();
        var svpNoRoundProjId = Guid.NewGuid();

        var r1CompatRoundId = Guid.NewGuid();
        var r2Round1Id = Guid.NewGuid();
        var r2Round2Id = Guid.NewGuid();
        var r2DocId = Guid.NewGuid();
        var draftRoundId = Guid.NewGuid();

        using var db = CreateDbWithTenant(dbName, tenantId);
        var uow = NoticeOfAwardTestHelpers.CreateUnitOfWork(db);

        db.ProcurementModes!.AddRange(
            new ProcurementMode { Id = compModeId, Name = "Public Bidding" },
            new ProcurementMode { Id = svpModeId, Name = "Small Value Procurement (SVP)" });

        // 1. Round 1 compatibility (Active Round 1, project.Status == "Posted", no BiddingDoc)
        db.ProcurementProjects!.Add(new ProcurementProject
        {
            Id = r1CompatProjId,
            TenantId = tenantId,
            Title = "Round 1 Compat Project",
            ProcurementModeId = compModeId,
            ABC = 1_000_000m,
            Status = "Posted"
        });
        db.BiddingRounds!.Add(new BiddingRound
        {
            Id = r1CompatRoundId,
            TenantId = tenantId,
            ProcurementProjectId = r1CompatProjId,
            RoundNumber = 1,
            Status = BiddingRoundStatus.Active,
            SnapshotABC = 1_000_000m,
            SnapshotProcurementModeName = "Public Bidding"
        });

        // 2. Unposted Active Round 2 (Round 1 Failed with Posted BiddingDoc; parent project retains stale Status == "Posted"; Round 2 has NO Posted BiddingDoc yet)
        db.ProcurementProjects!.Add(new ProcurementProject
        {
            Id = r2ProjId,
            TenantId = tenantId,
            Title = "Round 2 Visibility Project",
            ProcurementModeId = compModeId,
            ABC = 1_500_000m,
            Status = "Posted"
        });
        db.BiddingRounds!.AddRange(
            new BiddingRound { Id = r2Round1Id, TenantId = tenantId, ProcurementProjectId = r2ProjId, RoundNumber = 1, Status = BiddingRoundStatus.Failed, SnapshotABC = 1_500_000m, SnapshotProcurementModeName = "Public Bidding" },
            new BiddingRound { Id = r2Round2Id, TenantId = tenantId, ProcurementProjectId = r2ProjId, RoundNumber = 2, Status = BiddingRoundStatus.Active, SnapshotABC = 1_600_000m, SnapshotProcurementModeName = "Public Bidding" });
        db.BiddingDocuments!.Add(new BiddingDocument
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ProcurementProjectId = r2ProjId,
            BiddingRoundId = r2Round1Id,
            Status = "Posted"
        });

        // 3. Draft-only Round 1 (even with project.Status == "Posted")
        db.ProcurementProjects!.Add(new ProcurementProject
        {
            Id = draftOnlyProjId,
            TenantId = tenantId,
            Title = "Draft Only Round 1 Project",
            ProcurementModeId = compModeId,
            ABC = 800_000m,
            Status = "Posted"
        });
        db.BiddingRounds!.Add(new BiddingRound
        {
            Id = draftRoundId,
            TenantId = tenantId,
            ProcurementProjectId = draftOnlyProjId,
            RoundNumber = 1,
            Status = BiddingRoundStatus.Draft,
            SnapshotABC = 800_000m,
            SnapshotProcurementModeName = "Public Bidding"
        });

        // 4. Competitive project with NO rounds
        db.ProcurementProjects!.Add(new ProcurementProject
        {
            Id = noRoundCompProjId,
            TenantId = tenantId,
            Title = "Zero Round Competitive Project",
            ProcurementModeId = compModeId,
            ABC = 900_000m,
            Status = "Posted"
        });

        // 5. Non-competitive SVP project with NO rounds
        db.ProcurementProjects!.Add(new ProcurementProject
        {
            Id = svpNoRoundProjId,
            TenantId = tenantId,
            Title = "SVP Non-Competitive Project",
            ProcurementModeId = svpModeId,
            ABC = 200_000m,
            Status = "Posted"
        });

        await db.SaveChangesAsync();

        var listHandler = new GetPublicProjectsQueryHandler(uow);
        var detailHandler = new GetPublicProjectDetailQueryHandler(uow);
        var validateHandler = new ValidatePublicApplicationCommandHandler(uow);
        var submitHandler = new SubmitPublicApplicationCommandHandler(uow, new Mock<IFileStorageService>().Object);
        var fileRegistry = new FileRegistryService(
            db,
            new Mock<IFileStorageService>().Object,
            new Mock<IFileAccessPolicyService>().Object,
            Options.Create(new FileRegistryOptions()),
            NullLogger<FileRegistryService>.Instance);

        // A. Public Listing: ONLY Round 1 Compat and SVP Non-Competitive should appear.
        // Unposted Active Round 2, Draft-only Round 1, and 0-round Competitive MUST be excluded.
        var listBefore = await listHandler.Handle(new GetPublicProjectsQuery { PageNumber = 1, PageSize = 50 }, CancellationToken.None);
        var visibleIdsBefore = listBefore.Data!.Select(d => d.Id).ToList();
        visibleIdsBefore.Should().Contain(r1CompatProjId);
        visibleIdsBefore.Should().Contain(svpNoRoundProjId);
        visibleIdsBefore.Should().NotContain(r2ProjId);
        visibleIdsBefore.Should().NotContain(draftOnlyProjId);
        visibleIdsBefore.Should().NotContain(noRoundCompProjId);

        // B. Detail, Validate, Submit, Upload for Round 1 Compat & SVP -> ALL SUCCEED
        (await detailHandler.Handle(new GetPublicProjectDetailQuery(r1CompatProjId), CancellationToken.None)).Succeeded.Should().BeTrue();
        (await detailHandler.Handle(new GetPublicProjectDetailQuery(svpNoRoundProjId), CancellationToken.None)).Succeeded.Should().BeTrue();
        (await validateHandler.Handle(new ValidatePublicApplicationCommand(r1CompatProjId, "R1 Co", "100-001", "r1@co.test", "123", "Addr", "Rep", [], BiddingRoundId: r1CompatRoundId), CancellationToken.None)).Succeeded.Should().BeTrue();
        (await validateHandler.Handle(new ValidatePublicApplicationCommand(svpNoRoundProjId, "SVP Co", "100-002", "svp@co.test", "123", "Addr", "Rep", [], BiddingRoundId: null), CancellationToken.None)).Succeeded.Should().BeTrue();
        (await fileRegistry.ResolvePublicProjectTenantIdAsync(r1CompatProjId, CancellationToken.None)).Should().Be(tenantId);
        (await fileRegistry.ResolvePublicProjectTenantIdAsync(svpNoRoundProjId, CancellationToken.None)).Should().Be(tenantId);

        // C. Unposted Active Round 2 (Round 1's Posted doc MUST NOT leak into Round 2!) -> ALL REJECTED
        await FluentActions.Invoking(() => detailHandler.Handle(new GetPublicProjectDetailQuery(r2ProjId), CancellationToken.None))
            .Should().ThrowAsync<NotFoundException>();
        await FluentActions.Invoking(() => validateHandler.Handle(new ValidatePublicApplicationCommand(r2ProjId, "R2 Co", "200-001", "r2@co.test", "123", "Addr", "Rep", [], BiddingRoundId: r2Round2Id), CancellationToken.None))
            .Should().ThrowAsync<ForbiddenException>();
        await FluentActions.Invoking(() => submitHandler.Handle(new SubmitPublicApplicationCommand(r2ProjId, "R2 Co", "200-001", "r2@co.test", "123", "Addr", "Rep", [], BiddingRoundId: r2Round2Id), CancellationToken.None))
            .Should().ThrowAsync<ForbiddenException>();
        (await fileRegistry.ResolvePublicProjectTenantIdAsync(r2ProjId, CancellationToken.None)).Should().BeNull();

        // D. Draft-only Round 1 and 0-round Competitive -> ALL REJECTED
        await FluentActions.Invoking(() => detailHandler.Handle(new GetPublicProjectDetailQuery(draftOnlyProjId), CancellationToken.None))
            .Should().ThrowAsync<NotFoundException>();
        await FluentActions.Invoking(() => detailHandler.Handle(new GetPublicProjectDetailQuery(noRoundCompProjId), CancellationToken.None))
            .Should().ThrowAsync<NotFoundException>();
        (await fileRegistry.ResolvePublicProjectTenantIdAsync(draftOnlyProjId, CancellationToken.None)).Should().BeNull();
        (await fileRegistry.ResolvePublicProjectTenantIdAsync(noRoundCompProjId, CancellationToken.None)).Should().BeNull();

        // E. Now post Round 2's own BiddingDocument -> Round 2 becomes visible across ALL 5 surfaces
        db.BiddingDocuments!.Add(new BiddingDocument
        {
            Id = r2DocId,
            TenantId = tenantId,
            ProcurementProjectId = r2ProjId,
            BiddingRoundId = r2Round2Id,
            Status = "Posted"
        });
        await db.SaveChangesAsync();

        var listAfter = await listHandler.Handle(new GetPublicProjectsQuery { PageNumber = 1, PageSize = 50 }, CancellationToken.None);
        listAfter.Data!.Should().Contain(d => d.Id == r2ProjId && d.BiddingRoundId == r2Round2Id && d.RoundNumber == 2);
        var r2Detail = await detailHandler.Handle(new GetPublicProjectDetailQuery(r2ProjId), CancellationToken.None);
        r2Detail.Data!.BiddingRoundId.Should().Be(r2Round2Id);
        (await validateHandler.Handle(new ValidatePublicApplicationCommand(r2ProjId, "R2 Co", "200-001", "r2@co.test", "123", "Addr", "Rep", [], BiddingRoundId: r2Round2Id), CancellationToken.None)).Succeeded.Should().BeTrue();
        var r2Submit = await submitHandler.Handle(new SubmitPublicApplicationCommand(r2ProjId, "R2 Co", "200-001", "r2@co.test", "123", "Addr", "Rep", [], BiddingRoundId: r2Round2Id), CancellationToken.None);
        r2Submit.Succeeded.Should().BeTrue();
        (await fileRegistry.ResolvePublicProjectTenantIdAsync(r2ProjId, CancellationToken.None)).Should().Be(tenantId);

        // F. Gap 11: Soft-deleted Round 2 BiddingDocument CANNOT satisfy visibility
        var docToDelete = await db.BiddingDocuments!.FirstAsync(d => d.Id == r2DocId);
        docToDelete.IsDeleted = true;
        await db.SaveChangesAsync();

        var listAfterDelete = await listHandler.Handle(new GetPublicProjectsQuery { PageNumber = 1, PageSize = 50 }, CancellationToken.None);
        listAfterDelete.Data!.Should().NotContain(d => d.Id == r2ProjId);
        await FluentActions.Invoking(() => detailHandler.Handle(new GetPublicProjectDetailQuery(r2ProjId), CancellationToken.None))
            .Should().ThrowAsync<NotFoundException>();
        (await fileRegistry.ResolvePublicProjectTenantIdAsync(r2ProjId, CancellationToken.None)).Should().BeNull();
    }

    // ── NEW-3: EvaluateProjectBidsCommandHandler Envelope 2 guard ──

    [Fact]
    public async Task NEW3_EvaluateProjectBids_FailsClosedOnDeletedWrongRoundMissingOrUnopenedSchedule_AndAllowsValidOpening()
    {
        var dbName = $"NEW3_EvalGuard_{Guid.NewGuid()}";
        var tenantId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var round1Id = Guid.NewGuid();
        var round2Id = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var obActId = Guid.NewGuid();
        var validSchedId = Guid.NewGuid();
        var deletedSchedId = Guid.NewGuid();
        var wrongRoundSchedId = Guid.NewGuid();

        using var db = CreateDbWithTenant(dbName, tenantId);
        var uow = NoticeOfAwardTestHelpers.CreateUnitOfWork(db);
        var guard = new EnvelopeConfidentialityGuard(db);

        db.ProcurementActivityTypes!.Add(new ProcurementActivityType { Id = obActId, Name = "Bid Opening", SystemRole = ProcurementActivitySystemRole.SubmissionOpeningOfBids, IsActive = true });
        db.ProcurementProjects!.Add(new ProcurementProject { Id = projectId, TenantId = tenantId, Title = "Eval Guard Project", ABC = 1_000_000m, Status = "Posted" });
        db.BiddingRounds!.AddRange(
            new BiddingRound { Id = round1Id, TenantId = tenantId, ProcurementProjectId = projectId, RoundNumber = 1, Status = BiddingRoundStatus.Active, SnapshotABC = 1_000_000m },
            new BiddingRound { Id = round2Id, TenantId = tenantId, ProcurementProjectId = projectId, RoundNumber = 2, Status = BiddingRoundStatus.Draft, SnapshotABC = 1_000_000m });
        db.BiddingActivitySchedules!.AddRange(
            new BiddingActivitySchedule { Id = validSchedId, TenantId = tenantId, ProcurementProjectId = projectId, BiddingRoundId = round1Id, ProcurementActivityTypeId = obActId, StartDate = DateTime.UtcNow.AddDays(-1), EndDate = DateTime.UtcNow.AddDays(1) },
            new BiddingActivitySchedule { Id = deletedSchedId, TenantId = tenantId, ProcurementProjectId = projectId, BiddingRoundId = round1Id, ProcurementActivityTypeId = obActId, StartDate = DateTime.UtcNow.AddDays(-1), EndDate = DateTime.UtcNow.AddDays(1), IsDeleted = true },
            new BiddingActivitySchedule { Id = wrongRoundSchedId, TenantId = tenantId, ProcurementProjectId = projectId, BiddingRoundId = round2Id, ProcurementActivityTypeId = obActId, StartDate = DateTime.UtcNow.AddDays(-1), EndDate = DateTime.UtcNow.AddDays(1) });
        var sup1Id = Guid.NewGuid();
        var sup2Id = Guid.NewGuid();
        var sup3Id = Guid.NewGuid();
        var sup4Id = Guid.NewGuid();
        db.Suppliers!.AddRange(
            new Supplier { Id = supplierId, Name = "Guard Supplier 1" },
            new Supplier { Id = sup1Id, Name = "Guard Supplier 2" },
            new Supplier { Id = sup2Id, Name = "Guard Supplier 3" },
            new Supplier { Id = sup3Id, Name = "Guard Supplier 4" },
            new Supplier { Id = sup4Id, Name = "Guard Supplier 5" });

        var subDeletedSched = new BiddingSubmission
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ProcurementProjectId = projectId,
            BiddingRoundId = round1Id,
            SupplierId = supplierId,
            OriginalProposedAmount = 900_000m,
            BidOpeningRecord = new BidOpeningRecord
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                BiddingActivityScheduleId = deletedSchedId,
                Envelope1Result = "Passed",
                Envelope2Opened = true,
                AsReadBidAmount = 900_000m
            }
        };
        var subWrongRoundSched = new BiddingSubmission
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ProcurementProjectId = projectId,
            BiddingRoundId = round1Id,
            SupplierId = sup1Id,
            OriginalProposedAmount = 880_000m,
            BidOpeningRecord = new BidOpeningRecord
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                BiddingActivityScheduleId = wrongRoundSchedId,
                Envelope1Result = "Passed",
                Envelope2Opened = true,
                AsReadBidAmount = 880_000m
            }
        };
        var subMissingSched = new BiddingSubmission
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ProcurementProjectId = projectId,
            BiddingRoundId = round1Id,
            SupplierId = sup2Id,
            OriginalProposedAmount = 870_000m,
            BidOpeningRecord = new BidOpeningRecord
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                BiddingActivityScheduleId = Guid.NewGuid(), // non-existent schedule
                Envelope1Result = "Passed",
                Envelope2Opened = true,
                AsReadBidAmount = 870_000m
            }
        };
        var subUnopened = new BiddingSubmission
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ProcurementProjectId = projectId,
            BiddingRoundId = round1Id,
            SupplierId = sup3Id,
            OriginalProposedAmount = 860_000m,
            BidOpeningRecord = new BidOpeningRecord
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                BiddingActivityScheduleId = validSchedId,
                Envelope1Result = "Passed",
                Envelope2Opened = false,
                AsReadBidAmount = 860_000m
            }
        };
        var subValid = new BiddingSubmission
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ProcurementProjectId = projectId,
            BiddingRoundId = round1Id,
            SupplierId = sup4Id,
            OriginalProposedAmount = 850_000m,
            BidOpeningRecord = new BidOpeningRecord
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                BiddingActivityScheduleId = validSchedId,
                Envelope1Result = "Passed",
                Envelope2Opened = true,
                AsReadBidAmount = 850_000m
            }
        };

        db.BiddingSubmissions!.AddRange(subDeletedSched, subWrongRoundSched, subMissingSched, subUnopened, subValid);
        await db.SaveChangesAsync();

        var evalHandler = new EvaluateProjectBidsCommandHandler(uow, currentUserService, envelopeConfidentialityGuard: guard);

        foreach (var badRecordId in new[]
        {
            subDeletedSched.BidOpeningRecord!.Id,
            subWrongRoundSched.BidOpeningRecord!.Id,
            subMissingSched.BidOpeningRecord!.Id,
            subUnopened.BidOpeningRecord!.Id
        })
        {
            await FluentActions.Invoking(() => evalHandler.Handle(new EvaluateProjectBidsCommand
            {
                ProjectId = projectId,
                BiddingRoundId = round1Id,
                Request = new EvaluateProjectBidsRequest
                {
                    AwardCriterion = "LCRB",
                    Bidders = [new BidderEvaluationInput { BidOpeningRecordId = badRecordId, EvaluatedBidPrice = 850_000m, IsResponsive = true }]
                }
            }, CancellationToken.None)).Should().ThrowAsync<FluentValidation.ValidationException>();
        }

        // Valid opening record succeeds
        var ok = await evalHandler.Handle(new EvaluateProjectBidsCommand
        {
            ProjectId = projectId,
            BiddingRoundId = round1Id,
            Request = new EvaluateProjectBidsRequest
            {
                AwardCriterion = "LCRB",
                Bidders = [new BidderEvaluationInput { BidOpeningRecordId = subValid.BidOpeningRecord!.Id, EvaluatedBidPrice = 850_000m, IsResponsive = true }]
            }
        }, CancellationToken.None);
        ok.Succeeded.Should().BeTrue();
    }

    // ── NEW-4a & NEW-4b: Empty RoundId rejection + Post-award milestone Confirm/Lock/Regenerate ──

    [Fact]
    public async Task NEW4a_And_NEW4b_RejectsEmptyRoundId_AndHandlesPostAwardMilestoneConfirmLockRegenerate()
    {
        using var db = NoticeOfAwardTestHelpers.CreateInMemoryDbContext();
        var uow = NoticeOfAwardTestHelpers.CreateUnitOfWork(db);

        var projectId = Guid.NewGuid();
        var resId = Guid.NewGuid();
        var round1Id = Guid.NewGuid();
        var round2Id = Guid.NewGuid();
        var r1PreId = Guid.NewGuid();
        var r1PostId = Guid.NewGuid();
        var r2PreId = Guid.NewGuid();
        var actPreId = Guid.NewGuid();
        var actPostId = Guid.NewGuid();

        db.ProcurementActivityTypes!.AddRange(
            new ProcurementActivityType { Id = actPreId, Name = "Posting", SystemRole = ProcurementActivitySystemRole.AdvertisementPosting, DisplayOrder = 1, IsActive = true },
            new ProcurementActivityType { Id = actPostId, Name = "Contract Signing", SystemRole = ProcurementActivitySystemRole.ContractSigning, DisplayOrder = 2, IsActive = true });
        db.ProcurementProjects!.Add(new ProcurementProject { Id = projectId, Title = "Edge Case Project", ABC = 500_000m, Status = "Approved" });
        db.BACResolutions!.Add(new BACResolution { Id = resId, ProcurementProjectId = projectId, ResolutionNumber = "RES-4B", Status = "Approved" });
        db.BiddingRounds!.Add(new BiddingRound { Id = round1Id, ProcurementProjectId = projectId, RoundNumber = 1, Status = BiddingRoundStatus.Draft, SnapshotABC = 500_000m });
        db.BiddingActivitySchedules!.AddRange(
            new BiddingActivitySchedule { Id = r1PreId, ProcurementProjectId = projectId, BACResolutionId = resId, BiddingRoundId = round1Id, ProcurementActivityTypeId = actPreId, MilestoneOrder = 1, ScheduleStatus = "draft", StartDate = DateTime.UtcNow, EndDate = DateTime.UtcNow.AddDays(5) },
            new BiddingActivitySchedule { Id = r1PostId, ProcurementProjectId = projectId, BACResolutionId = resId, BiddingRoundId = null, ProcurementActivityTypeId = actPostId, MilestoneOrder = 2, ScheduleStatus = "draft", StartDate = DateTime.UtcNow.AddDays(10), EndDate = DateTime.UtcNow.AddDays(12) },
            // Unrelated Round 2 schedule under a different resolution
            new BiddingActivitySchedule { Id = r2PreId, ProcurementProjectId = projectId, BACResolutionId = Guid.NewGuid(), BiddingRoundId = round2Id, ProcurementActivityTypeId = actPreId, MilestoneOrder = 1, ScheduleStatus = "draft", StartDate = DateTime.UtcNow.AddDays(20), EndDate = DateTime.UtcNow.AddDays(25) });
        await db.SaveChangesAsync();

        // 4a: Empty Guid.Empty rejected in both ActivateBiddingRoundCommandHandler and BiddingRoundContextValidator
        var activateHandler = new ActivateBiddingRoundCommandHandler(uow, currentUserService);
        await FluentActions.Invoking(() => activateHandler.Handle(new ActivateBiddingRoundCommand(projectId, Guid.Empty), CancellationToken.None))
            .Should().ThrowAsync<FluentValidation.ValidationException>();

        var validator = new BiddingRoundContextValidator(uow);
        await FluentActions.Invoking(() => validator.ResolveAndValidateAsync(projectId, Guid.Empty, BiddingRoundStageRequirement.DraftOnly, CancellationToken.None))
            .Should().ThrowAsync<FluentValidation.ValidationException>();

        // 4b: Confirm using the SINGLE post-award milestone Id (BiddingRoundId == null) -> confirms BOTH Round 1 pre-award AND post-award, preserves null on post-award, does not touch Round 2
        var confirmHandler = new ConfirmBiddingScheduleCommandHandler(uow);
        var confirmRes = await confirmHandler.Handle(new ConfirmBiddingScheduleCommand(r1PostId, "BAC Officer"), CancellationToken.None);
        confirmRes.Succeeded.Should().BeTrue();
        (await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == r1PreId)).ScheduleStatus.Should().Be("confirmed");
        var postAfterConfirm = await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == r1PostId);
        postAfterConfirm.ScheduleStatus.Should().Be("confirmed");
        postAfterConfirm.BiddingRoundId.Should().BeNull();
        (await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == r2PreId)).ScheduleStatus.Should().Be("draft");

        // 4b: Regenerate rejects if ANY row is confirmed/locked even if another row is draft
        var preRow = await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == r1PreId);
        preRow.ScheduleStatus = "draft"; // simulate mixed state where first row is draft but post-award is confirmed
        await db.SaveChangesAsync();

        var regenHandler = new RegenerateBiddingScheduleCommandHandler(uow);
        var regenRes = await regenHandler.Handle(new RegenerateBiddingScheduleCommand(resId, "2026-07-01", "goods", "Admin", round1Id), CancellationToken.None);
        regenRes.Succeeded.Should().BeFalse();
        regenRes.Message.Should().Contain("immutable");

        // Restore preRow to confirmed and Lock using single post-award milestone Id
        preRow.ScheduleStatus = "confirmed";
        await db.SaveChangesAsync();

        var lockHandler = new LockBiddingScheduleCommandHandler(uow);
        var lockRes = await lockHandler.Handle(new LockBiddingScheduleCommand(r1PostId, "BAC Chair"), CancellationToken.None);
        lockRes.Succeeded.Should().BeTrue();
        (await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == r1PreId)).IsLocked.Should().BeTrue();
        (await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == r1PostId)).IsLocked.Should().BeTrue();
        (await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == r2PreId)).IsLocked.Should().BeFalse();
    }

    // ── NEW-4c: GetAvailableAwardBacResolutions blocks AOB fallback for round-scoped/multi-round competitive resolutions ──

    [Fact]
    public async Task NEW4c_GetAvailableAwardBacResolutions_BlocksAobFallbackForRoundScopedCompetitive_PreservesSvpAob()
    {
        using var db = NoticeOfAwardTestHelpers.CreateInMemoryDbContext();
        var uow = NoticeOfAwardTestHelpers.CreateUnitOfWork(db);

        var compModeId = Guid.NewGuid();
        var svpModeId = Guid.NewGuid();
        var compProjId = Guid.NewGuid();
        var svpProjId = Guid.NewGuid();
        var round1Id = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var compAobId = Guid.NewGuid();
        var svpAobId = Guid.NewGuid();
        var compResId = Guid.NewGuid();
        var svpResId = Guid.NewGuid();

        db.ProcurementModes!.AddRange(
            new ProcurementMode { Id = compModeId, Name = "Public Bidding" },
            new ProcurementMode { Id = svpModeId, Name = "Small Value Procurement (SVP)" });
        db.Suppliers!.Add(new Supplier { Id = supplierId, Name = "AOB Winner Corp" });

        // Competitive project with Round 1, round-scoped BACResolution, NO BiddingAwardRecommendation, but an unrelated AOB mapping
        db.ProcurementProjects!.Add(new ProcurementProject { Id = compProjId, Title = "Hybrid Comp Project", ProcurementModeId = compModeId, ABC = 1_000_000m, Status = "Approved" });
        db.BiddingRounds!.Add(new BiddingRound { Id = round1Id, ProcurementProjectId = compProjId, RoundNumber = 1, Status = BiddingRoundStatus.Active, SnapshotABC = 1_000_000m });
        db.BACResolutions!.Add(new BACResolution { Id = compResId, ProcurementProjectId = compProjId, BiddingRoundId = round1Id, ResolutionNumber = "RES-COMP-AOB", Status = "Approved" });
        db.AOBs!.Add(new ERPEZ.Domain.Entities.Procurement.AOB { Id = compAobId, AOBNumber = "AOB-COMP-1", Status = StatusEnum.Approved });
        db.AOBProcurementProjectMappings!.Add(new AOBProcurementProjectMapping { Id = Guid.NewGuid(), AOBId = compAobId, ProcurementProjectId = compProjId });
        db.AOBAwardedItems!.Add(new AOBAwardedItem { Id = Guid.NewGuid(), AOBId = compAobId, WinningSupplierId = supplierId, TotalAwardedAmount = 950_000m });

        // Multi-round competitive project with unlinked NULL-round resolution + unrelated AOB -> MUST NOT fall back to AOB
        var multiProjId = Guid.NewGuid();
        var multiResId = Guid.NewGuid();
        var multiAobId = Guid.NewGuid();
        db.ProcurementProjects!.Add(new ProcurementProject { Id = multiProjId, Title = "Multi-Round Comp Project", ProcurementModeId = compModeId, ABC = 1_200_000m, Status = "Approved" });
        db.BiddingRounds!.AddRange(
            new BiddingRound { Id = Guid.NewGuid(), ProcurementProjectId = multiProjId, RoundNumber = 1, Status = BiddingRoundStatus.Failed, SnapshotABC = 1_200_000m },
            new BiddingRound { Id = Guid.NewGuid(), ProcurementProjectId = multiProjId, RoundNumber = 2, Status = BiddingRoundStatus.Active, SnapshotABC = 1_200_000m });
        db.BACResolutions!.Add(new BACResolution { Id = multiResId, ProcurementProjectId = multiProjId, BiddingRoundId = null, ResolutionNumber = "RES-MULTI-NULL", Status = "Approved" });
        db.AOBs!.Add(new ERPEZ.Domain.Entities.Procurement.AOB { Id = multiAobId, AOBNumber = "AOB-MULTI-1", Status = StatusEnum.Approved });
        db.AOBProcurementProjectMappings!.Add(new AOBProcurementProjectMapping { Id = Guid.NewGuid(), AOBId = multiAobId, ProcurementProjectId = multiProjId });
        db.AOBAwardedItems!.Add(new AOBAwardedItem { Id = Guid.NewGuid(), AOBId = multiAobId, WinningSupplierId = supplierId, TotalAwardedAmount = 1_100_000m });

        // Legacy zero-round project with unlinked NULL-round resolution + AOB -> legacy AOB fallback preserved
        db.ProcurementProjects!.Add(new ProcurementProject { Id = svpProjId, Title = "Legacy Zero-Round AOB Project", ProcurementModeId = compModeId, ABC = 200_000m, Status = "Approved" });
        db.BACResolutions!.Add(new BACResolution { Id = svpResId, ProcurementProjectId = svpProjId, BiddingRoundId = null, ResolutionNumber = "RES-LEGACY-AOB", Status = "Approved" });
        db.AOBs!.Add(new ERPEZ.Domain.Entities.Procurement.AOB { Id = svpAobId, AOBNumber = "AOB-LEGACY-1", Status = StatusEnum.Approved });
        db.AOBProcurementProjectMappings!.Add(new AOBProcurementProjectMapping { Id = Guid.NewGuid(), AOBId = svpAobId, ProcurementProjectId = svpProjId });
        db.AOBAwardedItems!.Add(new AOBAwardedItem { Id = Guid.NewGuid(), AOBId = svpAobId, WinningSupplierId = supplierId, TotalAwardedAmount = 180_000m });

        await db.SaveChangesAsync();

        var queryHandler = new GetAvailableAwardBacResolutionsQueryHandler(uow);
        var result = await queryHandler.Handle(new GetAvailableAwardBacResolutionsQuery(), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.Data!.Should().NotContain(r => r.Id == compResId);
        result.Data!.Should().NotContain(r => r.Id == multiResId);
        result.Data!.Should().Contain(r => r.Id == svpResId && r.AwardedAmount == 180_000m);
    }

    // ── Gap 11: UpdateBiddingActivityScheduleCommandHandler cross-round & post-award isolation ──

    [Fact]
    public async Task Gap11_UpdateBiddingActivitySchedule_CascadesOnlyWithinSameRound_LeavesOtherRoundAndPostAwardUntouched()
    {
        using var db = NoticeOfAwardTestHelpers.CreateInMemoryDbContext();
        var uow = NoticeOfAwardTestHelpers.CreateUnitOfWork(db);

        var projectId = Guid.NewGuid();
        var round1Id = Guid.NewGuid();
        var round2Id = Guid.NewGuid();
        var actPostId = Guid.NewGuid();
        var actPreBidId = Guid.NewGuid();
        var actNoaId = Guid.NewGuid();

        var r1Step1Id = Guid.NewGuid();
        var r1Step2Id = Guid.NewGuid();
        var r2Step1Id = Guid.NewGuid();
        var postAwardId = Guid.NewGuid();

        var r2OriginalStart = new DateTime(2026, 8, 10, 0, 0, 0, DateTimeKind.Utc);
        var r2OriginalEnd = new DateTime(2026, 8, 14, 0, 0, 0, DateTimeKind.Utc);
        var postOriginalStart = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);
        var postOriginalEnd = new DateTime(2026, 9, 5, 0, 0, 0, DateTimeKind.Utc);

        db.ProcurementActivityTypes!.AddRange(
            new ProcurementActivityType { Id = actPostId, Name = "Posting", SystemRole = ProcurementActivitySystemRole.AdvertisementPosting, IsActive = true },
            new ProcurementActivityType { Id = actPreBidId, Name = "Pre-Bid", SystemRole = ProcurementActivitySystemRole.PreBidConference, IsActive = true },
            new ProcurementActivityType { Id = actNoaId, Name = "NOA", SystemRole = ProcurementActivitySystemRole.NoticeOfAward, IsActive = true });
        db.ProcurementProjects!.Add(new ProcurementProject { Id = projectId, Title = "Cascade Isolation Project", ABC = 500_000m, Status = "Approved" });
        db.BiddingRounds!.AddRange(
            new BiddingRound { Id = round1Id, ProcurementProjectId = projectId, RoundNumber = 1, Status = BiddingRoundStatus.Active, SnapshotABC = 500_000m },
            new BiddingRound { Id = round2Id, ProcurementProjectId = projectId, RoundNumber = 2, Status = BiddingRoundStatus.Draft, SnapshotABC = 500_000m });
        db.BiddingActivitySchedules!.AddRange(
            new BiddingActivitySchedule { Id = r1Step1Id, ProcurementProjectId = projectId, BiddingRoundId = round1Id, ProcurementActivityTypeId = actPostId, StartDate = new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc), EndDate = new DateTime(2026, 7, 3, 0, 0, 0, DateTimeKind.Utc) },
            new BiddingActivitySchedule { Id = r1Step2Id, ProcurementProjectId = projectId, BiddingRoundId = round1Id, ProcurementActivityTypeId = actPreBidId, StartDate = new DateTime(2026, 7, 6, 0, 0, 0, DateTimeKind.Utc), EndDate = new DateTime(2026, 7, 8, 0, 0, 0, DateTimeKind.Utc) },
            new BiddingActivitySchedule { Id = r2Step1Id, ProcurementProjectId = projectId, BiddingRoundId = round2Id, ProcurementActivityTypeId = actPostId, StartDate = r2OriginalStart, EndDate = r2OriginalEnd },
            new BiddingActivitySchedule { Id = postAwardId, ProcurementProjectId = projectId, BiddingRoundId = null, ProcurementActivityTypeId = actNoaId, StartDate = postOriginalStart, EndDate = postOriginalEnd });
        await db.SaveChangesAsync();

        var updateHandler = new UpdateBiddingActivityScheduleCommandHandler(uow);
        var newR1Step1End = new DateTime(2026, 7, 10, 0, 0, 0, DateTimeKind.Utc);
        var res = await updateHandler.Handle(new UpdateBiddingActivityScheduleCommand
        {
            ProjectId = projectId,
            ScheduleId = r1Step1Id,
            ScheduleRequest = new UpdateBiddingActivityScheduleRequest
            {
                ProcurementActivityTypeId = actPostId,
                StartDate = new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
                EndDate = newR1Step1End,
                Venue = "BAC Office",
                Status = "Pending"
            }
        }, CancellationToken.None);

        res.Succeeded.Should().BeTrue();

        // Round 1 step 2 cascaded to start on newR1Step1End
        var r1Step2After = await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == r1Step2Id);
        r1Step2After.StartDate.Should().Be(newR1Step1End);

        // Round 2 step 1 and project-level post-award milestone MUST remain completely unchanged
        var r2Step1After = await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == r2Step1Id);
        r2Step1After.StartDate.Should().Be(r2OriginalStart);
        r2Step1After.EndDate.Should().Be(r2OriginalEnd);

        var postAfter = await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == postAwardId);
        postAfter.StartDate.Should().Be(postOriginalStart);
        postAfter.EndDate.Should().Be(postOriginalEnd);
        postAfter.BiddingRoundId.Should().BeNull();
    }

    // ── Phase A.2.1d: Multi-round Confirm/Lock ambiguity, soft-deleted schedule rejection, explicit round preservation ──

    [Fact]
    public async Task A21d_ConfirmAndLockBiddingSchedule_RejectsMultiRoundAmbiguityAndDeletedSchedule_PreservesExplicitRoundAndPostAward()
    {
        using var db = NoticeOfAwardTestHelpers.CreateInMemoryDbContext();
        var uow = NoticeOfAwardTestHelpers.CreateUnitOfWork(db);

        var projectId = Guid.NewGuid();
        var resId = Guid.NewGuid();
        var round1Id = Guid.NewGuid();
        var round2Id = Guid.NewGuid();
        var actPreId = Guid.NewGuid();
        var actPostId = Guid.NewGuid();

        var r1SchedId = Guid.NewGuid();
        var r2SchedId = Guid.NewGuid();
        var postAwardId = Guid.NewGuid();
        var deletedSchedId = Guid.NewGuid();

        db.ProcurementActivityTypes!.AddRange(
            new ProcurementActivityType { Id = actPreId, Name = "Posting", SystemRole = ProcurementActivitySystemRole.AdvertisementPosting, DisplayOrder = 1, IsActive = true },
            new ProcurementActivityType { Id = actPostId, Name = "Contract Signing", SystemRole = ProcurementActivitySystemRole.ContractSigning, DisplayOrder = 2, IsActive = true });
        db.ProcurementProjects!.Add(new ProcurementProject { Id = projectId, Title = "Multi-Round Schedule Ambiguity Project", ABC = 750_000m, Status = "Approved" });
        db.BACResolutions!.Add(new BACResolution { Id = resId, ProcurementProjectId = projectId, ResolutionNumber = "RES-A21D-MULTI", Status = "Approved" });
        db.BiddingRounds!.AddRange(
            new BiddingRound { Id = round1Id, ProcurementProjectId = projectId, RoundNumber = 1, Status = BiddingRoundStatus.Draft, SnapshotABC = 750_000m },
            new BiddingRound { Id = round2Id, ProcurementProjectId = projectId, RoundNumber = 2, Status = BiddingRoundStatus.Draft, SnapshotABC = 750_000m });
        db.BiddingActivitySchedules!.AddRange(
            new BiddingActivitySchedule { Id = r1SchedId, ProcurementProjectId = projectId, BACResolutionId = resId, BiddingRoundId = round1Id, ProcurementActivityTypeId = actPreId, MilestoneOrder = 1, ScheduleStatus = "draft", StartDate = DateTime.UtcNow, EndDate = DateTime.UtcNow.AddDays(5) },
            new BiddingActivitySchedule { Id = r2SchedId, ProcurementProjectId = projectId, BACResolutionId = resId, BiddingRoundId = round2Id, ProcurementActivityTypeId = actPreId, MilestoneOrder = 1, ScheduleStatus = "draft", StartDate = DateTime.UtcNow.AddDays(20), EndDate = DateTime.UtcNow.AddDays(25) },
            new BiddingActivitySchedule { Id = postAwardId, ProcurementProjectId = projectId, BACResolutionId = resId, BiddingRoundId = null, ProcurementActivityTypeId = actPostId, MilestoneOrder = 2, ScheduleStatus = "draft", StartDate = DateTime.UtcNow.AddDays(30), EndDate = DateTime.UtcNow.AddDays(32) },
            new BiddingActivitySchedule { Id = deletedSchedId, ProcurementProjectId = projectId, BACResolutionId = resId, BiddingRoundId = round1Id, ProcurementActivityTypeId = actPreId, MilestoneOrder = 99, ScheduleStatus = "draft", IsDeleted = true, StartDate = DateTime.UtcNow, EndDate = DateTime.UtcNow.AddDays(1) });
        await db.SaveChangesAsync();

        var confirmHandler = new ConfirmBiddingScheduleCommandHandler(uow);
        var lockHandler = new LockBiddingScheduleCommandHandler(uow);

        // 1. Ambiguous Confirm using BACResolutionId (spans Round 1 & Round 2) -> ConflictException
        await FluentActions.Invoking(() => confirmHandler.Handle(new ConfirmBiddingScheduleCommand(resId, "BAC Officer"), CancellationToken.None))
            .Should().ThrowAsync<ConflictException>()
            .WithMessage("*Multiple bidding rounds*");

        // 2. Ambiguous Confirm using null-round post-award milestone Id under multi-round resolution -> ConflictException
        await FluentActions.Invoking(() => confirmHandler.Handle(new ConfirmBiddingScheduleCommand(postAwardId, "BAC Officer"), CancellationToken.None))
            .Should().ThrowAsync<ConflictException>()
            .WithMessage("*Multiple bidding rounds*");

        // 3. Soft-deleted schedule Id cannot be used for resolution -> fails cleanly
        var deletedConfirm = await confirmHandler.Handle(new ConfirmBiddingScheduleCommand(deletedSchedId, "BAC Officer"), CancellationToken.None);
        deletedConfirm.Succeeded.Should().BeFalse();

        // 4. Uniquely identifiable Round 1 schedule Id -> confirms ONLY Round 1 + null-round post-award, leaves Round 2 draft, does NOT activate Round 1
        var r1Confirm = await confirmHandler.Handle(new ConfirmBiddingScheduleCommand(r1SchedId, "BAC Officer"), CancellationToken.None);
        r1Confirm.Succeeded.Should().BeTrue();
        (await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == r1SchedId)).ScheduleStatus.Should().Be("confirmed");
        var postAfterConfirm = await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == postAwardId);
        postAfterConfirm.ScheduleStatus.Should().Be("confirmed");
        postAfterConfirm.BiddingRoundId.Should().BeNull();
        (await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == r2SchedId)).ScheduleStatus.Should().Be("draft");
        (await db.BiddingRounds!.FirstAsync(r => r.Id == round1Id)).Status.Should().Be(BiddingRoundStatus.Draft);

        // 5. Ambiguous Lock using BACResolutionId or post-award milestone Id -> ConflictException
        await FluentActions.Invoking(() => lockHandler.Handle(new LockBiddingScheduleCommand(resId, "BAC Chair"), CancellationToken.None))
            .Should().ThrowAsync<ConflictException>()
            .WithMessage("*Multiple bidding rounds*");
        await FluentActions.Invoking(() => lockHandler.Handle(new LockBiddingScheduleCommand(postAwardId, "BAC Chair"), CancellationToken.None))
            .Should().ThrowAsync<ConflictException>()
            .WithMessage("*Multiple bidding rounds*");

        // 6. Soft-deleted schedule Id on Lock -> fails cleanly
        var deletedLock = await lockHandler.Handle(new LockBiddingScheduleCommand(deletedSchedId, "BAC Chair"), CancellationToken.None);
        deletedLock.Succeeded.Should().BeFalse();

        // 7. Uniquely identifiable Round 1 schedule Id on Lock -> locks ONLY Round 1 + null-round post-award, leaves Round 2 unlocked, does NOT activate Round 1
        var r1Lock = await lockHandler.Handle(new LockBiddingScheduleCommand(r1SchedId, "BAC Chair"), CancellationToken.None);
        r1Lock.Succeeded.Should().BeTrue();
        (await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == r1SchedId)).IsLocked.Should().BeTrue();
        var postAfterLock = await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == postAwardId);
        postAfterLock.IsLocked.Should().BeTrue();
        postAfterLock.BiddingRoundId.Should().BeNull();
        (await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == r2SchedId)).IsLocked.Should().BeFalse();
        (await db.BiddingRounds!.FirstAsync(r => r.Id == round1Id)).Status.Should().Be(BiddingRoundStatus.Draft);
    }

    // ── Phase A.2.1d: Mandatory IEnvelopeConfidentialityGuard on EvaluateSupplierApplicationCommandHandler ──

    [Fact]
    public async Task A21d_EvaluateSupplierApplication_RequiresConfidentialityGuard_AndFailsClosedOnMismatchedOrDeletedSchedule()
    {
        var dbName = $"A21d_EvalAppGuard_{Guid.NewGuid()}";
        var tenantId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var round1Id = Guid.NewGuid();
        var round2Id = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var obActId = Guid.NewGuid();
        var r2SchedId = Guid.NewGuid();
        var deletedSchedId = Guid.NewGuid();
        var checklistEnv2Id = Guid.NewGuid();

        using var db = CreateDbWithTenant(dbName, tenantId);
        var uow = NoticeOfAwardTestHelpers.CreateUnitOfWork(db);
        var guard = new EnvelopeConfidentialityGuard(db);

        // 1. Null guard must throw ArgumentNullException (no weaker optional fallback)
        FluentActions.Invoking(() => new EvaluateSupplierApplicationCommandHandler(uow, null!))
            .Should().Throw<ArgumentNullException>();

        db.ProcurementActivityTypes!.Add(new ProcurementActivityType { Id = obActId, Name = "Opening", SystemRole = ProcurementActivitySystemRole.SubmissionOpeningOfBids, IsActive = true });
        db.ProcurementProjects!.Add(new ProcurementProject { Id = projectId, TenantId = tenantId, Title = "Guard App Eval Project", ABC = 500_000m, Status = "Posted" });
        db.BiddingRounds!.AddRange(
            new BiddingRound { Id = round1Id, TenantId = tenantId, ProcurementProjectId = projectId, RoundNumber = 1, Status = BiddingRoundStatus.Active, SnapshotABC = 500_000m },
            new BiddingRound { Id = round2Id, TenantId = tenantId, ProcurementProjectId = projectId, RoundNumber = 2, Status = BiddingRoundStatus.Draft, SnapshotABC = 500_000m });
        db.BiddingActivitySchedules!.AddRange(
            new BiddingActivitySchedule { Id = r2SchedId, TenantId = tenantId, ProcurementProjectId = projectId, BiddingRoundId = round2Id, ProcurementActivityTypeId = obActId, StartDate = DateTime.UtcNow.AddDays(-1), EndDate = DateTime.UtcNow.AddDays(1) },
            new BiddingActivitySchedule { Id = deletedSchedId, TenantId = tenantId, ProcurementProjectId = projectId, BiddingRoundId = round1Id, ProcurementActivityTypeId = obActId, StartDate = DateTime.UtcNow.AddDays(-1), EndDate = DateTime.UtcNow.AddDays(1), IsDeleted = true });
        db.Suppliers!.Add(new Supplier { Id = supplierId, Name = "App Guard Supplier" });
        db.ProjectDocumentChecklists!.Add(new ProjectDocumentChecklist { Id = checklistEnv2Id, ProcurementProjectId = projectId, CustomDocumentName = "Financial Bid", EnvelopeType = 2, IsRequired = true });

        var appWrongRoundId = Guid.NewGuid();
        var appDeletedSchedId = Guid.NewGuid();

        db.PublicSupplierApplications!.AddRange(
            new PublicSupplierApplication
            {
                Id = appWrongRoundId,
                TenantId = tenantId,
                ProcurementProjectId = projectId,
                BiddingRoundId = round1Id,
                CompanyName = "Wrong Round Corp",
                TinNumber = "111-222-333",
                Status = "Pending",
                UploadedDocuments = [new ApplicationUploadedDocument { Id = Guid.NewGuid(), ChecklistItemId = checklistEnv2Id, OriginalFileName = "fin1.pdf", BlobStorageUrl = "https://secret/fin1.pdf" }]
            },
            new PublicSupplierApplication
            {
                Id = appDeletedSchedId,
                TenantId = tenantId,
                ProcurementProjectId = projectId,
                BiddingRoundId = round1Id,
                CompanyName = "Deleted Sched Corp",
                TinNumber = "444-555-666",
                Status = "Pending",
                UploadedDocuments = [new ApplicationUploadedDocument { Id = Guid.NewGuid(), ChecklistItemId = checklistEnv2Id, OriginalFileName = "fin2.pdf", BlobStorageUrl = "https://secret/fin2.pdf" }]
            });

        db.BiddingSubmissions!.AddRange(
            new BiddingSubmission
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                ProcurementProjectId = projectId,
                BiddingRoundId = round1Id,
                SupplierId = supplierId,
                PublicSupplierApplicationId = appWrongRoundId,
                OriginalProposedAmount = 420_000m,
                BidOpeningRecord = new BidOpeningRecord
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    BiddingActivityScheduleId = r2SchedId, // Round 2 schedule on Round 1 submission!
                    Envelope1Result = "Passed",
                    Envelope2Opened = true,
                    AsReadBidAmount = 420_000m
                }
            },
            new BiddingSubmission
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                ProcurementProjectId = projectId,
                BiddingRoundId = round1Id,
                SupplierId = supplierId,
                PublicSupplierApplicationId = appDeletedSchedId,
                OriginalProposedAmount = 410_000m,
                BidOpeningRecord = new BidOpeningRecord
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    BiddingActivityScheduleId = deletedSchedId, // Soft-deleted schedule!
                    Envelope1Result = "Passed",
                    Envelope2Opened = true,
                    AsReadBidAmount = 410_000m
                }
            });
        await db.SaveChangesAsync();

        var handler = new EvaluateSupplierApplicationCommandHandler(uow, guard);

        // 2. Wrong-round schedule MUST fail closed (mask financial amount and Envelope 2 URL)
        var resWrongRound = await handler.Handle(new EvaluateSupplierApplicationCommand
        {
            ProjectId = projectId,
            ApplicationId = appWrongRoundId,
            Request = new EvaluateSupplierApplicationRequest { EvaluationStatus = "Passed", Remarks = "Eligible" }
        }, CancellationToken.None);
        resWrongRound.Succeeded.Should().BeTrue();
        resWrongRound.Data!.IsFinancialOpened.Should().BeFalse();
        resWrongRound.Data.TotalBidAmount.Should().BeNull();
        resWrongRound.Data.Documents.Single(d => d.EnvelopeType == 2).Url.Should().BeNull();

        // 3. Soft-deleted schedule MUST fail closed
        var resDeletedSched = await handler.Handle(new EvaluateSupplierApplicationCommand
        {
            ProjectId = projectId,
            ApplicationId = appDeletedSchedId,
            Request = new EvaluateSupplierApplicationRequest { EvaluationStatus = "Passed", Remarks = "Eligible" }
        }, CancellationToken.None);
        resDeletedSched.Succeeded.Should().BeTrue();
        resDeletedSched.Data!.IsFinancialOpened.Should().BeFalse();
        resDeletedSched.Data.TotalBidAmount.Should().BeNull();
        resDeletedSched.Data.Documents.Single(d => d.EnvelopeType == 2).Url.Should().BeNull();
    }

    // ── Phase A.2.1e (H-1): Scenarios A, B, C, F — Round 1 then Round 2 independent Confirm & Lock with shared post-award milestones ──

    [Fact]
    public async Task A21e_Round1ThenRound2_ConfirmAndLock_IndependentWithSharedPostAward_AndPreservesIsolation()
    {
        using var db = NoticeOfAwardTestHelpers.CreateInMemoryDbContext();
        var uow = NoticeOfAwardTestHelpers.CreateUnitOfWork(db);

        var projectId = Guid.NewGuid();
        var resId = Guid.NewGuid();
        var round1Id = Guid.NewGuid();
        var round2Id = Guid.NewGuid();
        var actPreId = Guid.NewGuid();
        var actPostId = Guid.NewGuid();
        var r1SchedId = Guid.NewGuid();
        var r2SchedId = Guid.NewGuid();
        var postAwardId = Guid.NewGuid();

        db.ProcurementActivityTypes!.AddRange(
            new ProcurementActivityType { Id = actPreId, Name = "Posting", SystemRole = ProcurementActivitySystemRole.AdvertisementPosting, DisplayOrder = 1, IsActive = true },
            new ProcurementActivityType { Id = actPostId, Name = "Notice of Award", SystemRole = ProcurementActivitySystemRole.NoticeOfAward, DisplayOrder = 2, IsActive = true });
        db.ProcurementProjects!.Add(new ProcurementProject { Id = projectId, Title = "H1 Shared Post-Award Project", ABC = 900_000m, Status = "Approved" });
        db.BACResolutions!.Add(new BACResolution { Id = resId, ProcurementProjectId = projectId, ResolutionNumber = "RES-A21E-H1", Status = "Approved" });
        db.BiddingRounds!.AddRange(
            new BiddingRound { Id = round1Id, ProcurementProjectId = projectId, RoundNumber = 1, Status = BiddingRoundStatus.Draft, SnapshotABC = 900_000m },
            new BiddingRound { Id = round2Id, ProcurementProjectId = projectId, RoundNumber = 2, Status = BiddingRoundStatus.Draft, SnapshotABC = 900_000m });
        db.BiddingActivitySchedules!.AddRange(
            new BiddingActivitySchedule { Id = r1SchedId, ProcurementProjectId = projectId, BACResolutionId = resId, BiddingRoundId = round1Id, ProcurementActivityTypeId = actPreId, MilestoneOrder = 1, ScheduleStatus = "draft", StartDate = DateTime.UtcNow, EndDate = DateTime.UtcNow.AddDays(5) },
            new BiddingActivitySchedule { Id = r2SchedId, ProcurementProjectId = projectId, BACResolutionId = resId, BiddingRoundId = round2Id, ProcurementActivityTypeId = actPreId, MilestoneOrder = 1, ScheduleStatus = "draft", StartDate = DateTime.UtcNow.AddDays(15), EndDate = DateTime.UtcNow.AddDays(20) },
            new BiddingActivitySchedule { Id = postAwardId, ProcurementProjectId = projectId, BACResolutionId = resId, BiddingRoundId = null, ProcurementActivityTypeId = actPostId, MilestoneOrder = 2, ScheduleStatus = "draft", StartDate = DateTime.UtcNow.AddDays(30), EndDate = DateTime.UtcNow.AddDays(32) });
        await db.SaveChangesAsync();

        var confirmHandler = new ConfirmBiddingScheduleCommandHandler(uow);
        var lockHandler = new LockBiddingScheduleCommandHandler(uow);

        // Scenario F: Ambiguous multi-round BACResolutionId and shared post-award Id still throw ConflictException
        await FluentActions.Invoking(() => confirmHandler.Handle(new ConfirmBiddingScheduleCommand(resId, "Officer 1"), CancellationToken.None))
            .Should().ThrowAsync<ConflictException>();
        await FluentActions.Invoking(() => confirmHandler.Handle(new ConfirmBiddingScheduleCommand(postAwardId, "Officer 1"), CancellationToken.None))
            .Should().ThrowAsync<ConflictException>();

        // Scenario A + C: Confirm Round 1 -> confirms Round 1 & shared post-award; Round 2 stays draft
        var r1Confirm = await confirmHandler.Handle(new ConfirmBiddingScheduleCommand(r1SchedId, "Officer R1"), CancellationToken.None);
        r1Confirm.Succeeded.Should().BeTrue();
        var r1AfterConfirm = await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == r1SchedId);
        var postAfterR1Confirm = await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == postAwardId);
        var r1ConfirmedAt = r1AfterConfirm.ConfirmedAt;
        var postConfirmedAt = postAfterR1Confirm.ConfirmedAt;
        r1AfterConfirm.ScheduleStatus.Should().Be("confirmed");
        postAfterR1Confirm.ScheduleStatus.Should().Be("confirmed");
        postAfterR1Confirm.BiddingRoundId.Should().BeNull();
        (await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == r2SchedId)).ScheduleStatus.Should().Be("draft");

        // Scenario B: Lock Round 1 -> locks Round 1 & shared post-award; Round 2 stays draft/unlocked
        var r1Lock = await lockHandler.Handle(new LockBiddingScheduleCommand(r1SchedId, "Chair R1"), CancellationToken.None);
        r1Lock.Succeeded.Should().BeTrue();
        var r1AfterLock = await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == r1SchedId);
        var postAfterR1Lock = await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == postAwardId);
        var r1LockedAt = r1AfterLock.LockedAt;
        var postLockedAt = postAfterR1Lock.LockedAt;
        r1AfterLock.IsLocked.Should().BeTrue();
        postAfterR1Lock.IsLocked.Should().BeTrue();
        (await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == r2SchedId)).ScheduleStatus.Should().Be("draft");

        // Scenario A + B + C: Now Confirm Round 2 (even though shared post-award is already LOCKED by Round 1!)
        var r2Confirm = await confirmHandler.Handle(new ConfirmBiddingScheduleCommand(r2SchedId, "Officer R2"), CancellationToken.None);
        r2Confirm.Succeeded.Should().BeTrue();
        (await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == r2SchedId)).ScheduleStatus.Should().Be("confirmed");
        // Shared post-award milestone preserved untouched (still locked, original LockedAt/ConfirmedAt intact)
        var postAfterR2Confirm = await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == postAwardId);
        postAfterR2Confirm.ScheduleStatus.Should().Be("locked");
        postAfterR2Confirm.IsLocked.Should().BeTrue();
        postAfterR2Confirm.ConfirmedAt.Should().Be(postConfirmedAt);
        postAfterR2Confirm.LockedAt.Should().Be(postLockedAt);
        // Round 1 milestone completely untouched
        var r1AfterR2Confirm = await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == r1SchedId);
        r1AfterR2Confirm.ConfirmedAt.Should().Be(r1ConfirmedAt);
        r1AfterR2Confirm.LockedAt.Should().Be(r1LockedAt);
        r1AfterR2Confirm.ConfirmedBy.Should().Be("Officer R1");

        // Scenario B + C: Now Lock Round 2 (even though shared post-award is already LOCKED by Round 1!)
        var r2Lock = await lockHandler.Handle(new LockBiddingScheduleCommand(r2SchedId, "Chair R2"), CancellationToken.None);
        r2Lock.Succeeded.Should().BeTrue();
        var r2AfterLock = await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == r2SchedId);
        r2AfterLock.ScheduleStatus.Should().Be("locked");
        r2AfterLock.IsLocked.Should().BeTrue();
        r2AfterLock.LockedBy.Should().Be("Chair R2");

        // Shared post-award and Round 1 remain untouched with original audit timestamps
        var postFinal = await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == postAwardId);
        postFinal.LockedBy.Should().Be("Chair R1");
        postFinal.LockedAt.Should().Be(postLockedAt);
        postFinal.BiddingRoundId.Should().BeNull();
        (await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == r1SchedId)).LockedBy.Should().Be("Chair R1");

        // Neither round was implicitly activated
        (await db.BiddingRounds!.FirstAsync(r => r.Id == round1Id)).Status.Should().Be(BiddingRoundStatus.Draft);
        (await db.BiddingRounds!.FirstAsync(r => r.Id == round2Id)).Status.Should().Be(BiddingRoundStatus.Draft);
    }

    // ── Phase A.2.1e (H-1): Scenarios D & E — Null-round-only resolution + Unexpected shared milestone status rejection ──

    [Fact]
    public async Task A21e_NullRoundOnlyResolution_ConfirmAndLock_AndUnexpectedSharedMilestoneStatusRejection()
    {
        using var db = NoticeOfAwardTestHelpers.CreateInMemoryDbContext();
        var uow = NoticeOfAwardTestHelpers.CreateUnitOfWork(db);

        var projectId = Guid.NewGuid();
        var nullOnlyResId = Guid.NewGuid();
        var unexpectedResId = Guid.NewGuid();
        var round1Id = Guid.NewGuid();
        var actPreId = Guid.NewGuid();
        var actPostId = Guid.NewGuid();
        var nullOnlyPostId = Guid.NewGuid();
        var unexpectedR1Id = Guid.NewGuid();
        var unexpectedPostId = Guid.NewGuid();

        db.ProcurementActivityTypes!.AddRange(
            new ProcurementActivityType { Id = actPreId, Name = "Posting", SystemRole = ProcurementActivitySystemRole.AdvertisementPosting, DisplayOrder = 1, IsActive = true },
            new ProcurementActivityType { Id = actPostId, Name = "Contract Signing", SystemRole = ProcurementActivitySystemRole.ContractSigning, DisplayOrder = 2, IsActive = true });
        db.ProcurementProjects!.Add(new ProcurementProject { Id = projectId, Title = "Null-Only & Unexpected Status Project", ABC = 300_000m, Status = "Approved" });
        db.BACResolutions!.AddRange(
            new BACResolution { Id = nullOnlyResId, ProcurementProjectId = projectId, ResolutionNumber = "RES-NULL-ONLY", Status = "Approved" },
            new BACResolution { Id = unexpectedResId, ProcurementProjectId = projectId, ResolutionNumber = "RES-UNEXPECTED", Status = "Approved" });
        db.BiddingRounds!.Add(new BiddingRound { Id = round1Id, ProcurementProjectId = projectId, RoundNumber = 1, Status = BiddingRoundStatus.Draft, SnapshotABC = 300_000m });
        db.BiddingActivitySchedules!.AddRange(
            // Scenario D: Null-round-only resolution
            new BiddingActivitySchedule { Id = nullOnlyPostId, ProcurementProjectId = projectId, BACResolutionId = nullOnlyResId, BiddingRoundId = null, ProcurementActivityTypeId = actPostId, MilestoneOrder = 1, ScheduleStatus = "draft", StartDate = DateTime.UtcNow, EndDate = DateTime.UtcNow.AddDays(3) },
            // Scenario E: Round 1 draft + shared post-award in unexpected "cancelled" status
            new BiddingActivitySchedule { Id = unexpectedR1Id, ProcurementProjectId = projectId, BACResolutionId = unexpectedResId, BiddingRoundId = round1Id, ProcurementActivityTypeId = actPreId, MilestoneOrder = 1, ScheduleStatus = "draft", StartDate = DateTime.UtcNow, EndDate = DateTime.UtcNow.AddDays(5) },
            new BiddingActivitySchedule { Id = unexpectedPostId, ProcurementProjectId = projectId, BACResolutionId = unexpectedResId, BiddingRoundId = null, ProcurementActivityTypeId = actPostId, MilestoneOrder = 2, ScheduleStatus = "cancelled", StartDate = DateTime.UtcNow.AddDays(10), EndDate = DateTime.UtcNow.AddDays(12) });
        await db.SaveChangesAsync();

        var confirmHandler = new ConfirmBiddingScheduleCommandHandler(uow);
        var lockHandler = new LockBiddingScheduleCommandHandler(uow);

        // Scenario D: Null-round-only resolution confirms and locks cleanly
        var nullConfirm = await confirmHandler.Handle(new ConfirmBiddingScheduleCommand(nullOnlyResId, "Officer"), CancellationToken.None);
        nullConfirm.Succeeded.Should().BeTrue();
        (await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == nullOnlyPostId)).ScheduleStatus.Should().Be("confirmed");

        var nullLock = await lockHandler.Handle(new LockBiddingScheduleCommand(nullOnlyResId, "Chair"), CancellationToken.None);
        nullLock.Succeeded.Should().BeTrue();
        var nullPostFinal = await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == nullOnlyPostId);
        nullPostFinal.ScheduleStatus.Should().Be("locked");
        nullPostFinal.IsLocked.Should().BeTrue();
        nullPostFinal.BiddingRoundId.Should().BeNull();

        // Scenario E: Unexpected shared post-award status ("cancelled") MUST reject Confirm without silently overwriting
        var badConfirm = await confirmHandler.Handle(new ConfirmBiddingScheduleCommand(unexpectedR1Id, "Officer"), CancellationToken.None);
        badConfirm.Succeeded.Should().BeFalse();
        badConfirm.Message.Should().Contain("unexpected status");
        (await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == unexpectedR1Id)).ScheduleStatus.Should().Be("draft");
        (await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == unexpectedPostId)).ScheduleStatus.Should().Be("cancelled");

        // Scenario E (Lock): Round 1 confirmed + shared post-award still "draft" -> MUST reject Lock without silently overwriting
        var r1Row = await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == unexpectedR1Id);
        var postRow = await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == unexpectedPostId);
        r1Row.ScheduleStatus = "confirmed";
        postRow.ScheduleStatus = "draft";
        await db.SaveChangesAsync();

        var badLock = await lockHandler.Handle(new LockBiddingScheduleCommand(unexpectedR1Id, "Chair"), CancellationToken.None);
        badLock.Succeeded.Should().BeFalse();
        badLock.Message.Should().Contain("unexpected status");
        (await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == unexpectedR1Id)).IsLocked.Should().BeFalse();
        (await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == unexpectedPostId)).ScheduleStatus.Should().Be("draft");
    }

    // ── Phase A.2.1e (M-1 defense-in-depth): EvaluateEnvelope2OpeningRecord fails closed when BiddingSubmission is null ──

    [Fact]
    public void A21e_EvaluateEnvelope2OpeningRecord_FailsClosedWhenBiddingSubmissionIsNull()
    {
        var tenantId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var roundId = Guid.NewGuid();

        var openingWithoutSubmission = new BidOpeningRecord
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Envelope1Result = "Passed",
            Envelope2Opened = true,
            BiddingSubmission = null,
            BiddingActivitySchedule = new BiddingActivitySchedule
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                ProcurementProjectId = projectId,
                BiddingRoundId = roundId
            }
        };

        BiddingRoundContextValidator.EvaluateEnvelope2OpeningRecord(openingWithoutSubmission).Should().BeFalse();
    }
}

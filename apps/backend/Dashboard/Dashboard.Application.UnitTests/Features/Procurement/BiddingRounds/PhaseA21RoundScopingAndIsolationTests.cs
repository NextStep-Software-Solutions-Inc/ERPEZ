using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dashboard.Application.UnitTests.Features.Procurement.BidEvaluations;
using Dashboard.Application.UnitTests.Features.Procurement.NoticeOfAwards;
using ERPEZ.Application.Features.Procurement.BidEvaluations.Commands.CreateBiddingAwardRecommendation;
using ERPEZ.Application.Features.Procurement.BidEvaluations.Commands.EvaluateProjectBids;
using ERPEZ.Application.Features.Procurement.BidEvaluations.Commands.RecordBidOpening;
using ERPEZ.Application.Features.Procurement.BidEvaluations.Commands.SubmitBiddingPackage;
using ERPEZ.Application.Features.Procurement.BidEvaluations.Queries.GetProjectBidEvaluation;
using ERPEZ.Application.Features.Procurement.BidEvaluations.Queries.GetProjectBiddingSubmissions;
using ERPEZ.Application.Features.Procurement.BiddingActivitySchedules.Commands.UpdateBiddingActivitySchedule;
using ERPEZ.Application.Features.Procurement.BiddingRounds.Queries.GetBiddingRoundById;
using ERPEZ.Application.Features.Procurement.BiddingRounds.Queries.GetProjectBiddingRounds;
using ERPEZ.Application.Features.Procurement.BiddingSchedules.Commands.ConfirmBiddingSchedule;
using ERPEZ.Application.Features.Procurement.BiddingSchedules.Commands.LockBiddingSchedule;
using ERPEZ.Application.Features.Procurement.BiddingSchedules.Commands.RegenerateBiddingSchedule;
using ERPEZ.Application.Features.Procurement.BiddingSchedules.Commands.SetMilestoneCompletion;
using ERPEZ.Application.Features.Procurement.NoticeOfAwards.Commands.CreateNoticeOfAward;
using ERPEZ.Application.Features.Procurement.Projects.Commands.EvaluateSupplierApplication;
using ERPEZ.Application.Features.Procurement.Projects.Commands.PostProcurementProjectToPublicPortal;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Application.Services;
using ERPEZ.Domain.Entities.Planning;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Entities.Storage;
using ERPEZ.Domain.Enums;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Infrastructure.Persistence;
using ERPEZ.Infrastructure.Services;
using ERPEZ.Shared.Exceptions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace Dashboard.Application.UnitTests.Features.Procurement.BiddingRounds;

public class PhaseA21RoundScopingAndIsolationTests
{
    private readonly TestCurrentUserService currentUserService = new();

    private static (ApplicationDbContext Db, IUnitOfWork Uow, Guid TenantId) CreateContext(Guid? tenantId = null)
    {
        var db = NoticeOfAwardTestHelpers.CreateInMemoryDbContext();
        var uow = NoticeOfAwardTestHelpers.CreateUnitOfWork(db);
        return (db, uow, db.CurrentTenantId ?? Guid.Empty);
    }

    // ── 1. Stage-Aware Round Validation & Option B Temporary Compatibility ──

    [Fact]
    public async Task OptionB_OmittedRoundId_SucceedsForSingleRound1_AndFailsClosedForMultipleRounds()
    {
        var (db, uow, tenantId) = CreateContext();
        using var _ = db;

        var projectId = Guid.NewGuid();
        db.ProcurementProjects!.Add(new ProcurementProject
        {
            Id = projectId,
            TenantId = tenantId,
            Title = "Multi-Round Test Project",
            ABC = 1_000_000m,
            Status = "Posted"
        });
        var round1 = new BiddingRound
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ProcurementProjectId = projectId,
            RoundNumber = 1,
            Status = BiddingRoundStatus.Active,
            SnapshotABC = 1_000_000m
        };
        db.BiddingRounds!.Add(round1);
        await db.SaveChangesAsync();

        var validator = new BiddingRoundContextValidator(uow);

        // Single Round 1 -> Option B succeeds
        var resolved = await validator.ResolveAndValidateAsync(projectId, null, BiddingRoundStageRequirement.ActiveOnly);
        resolved.Id.Should().Be(round1.Id);

        // Add Round 2 -> Option B MUST fail closed (never silently pick active/latest)
        round1.Status = BiddingRoundStatus.Failed;
        var round2 = new BiddingRound
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ProcurementProjectId = projectId,
            RoundNumber = 2,
            Status = BiddingRoundStatus.Active,
            SnapshotABC = 1_200_000m
        };
        db.BiddingRounds!.Add(round2);
        await db.SaveChangesAsync();

        await FluentActions.Invoking(() =>
                validator.ResolveAndValidateAsync(projectId, null, BiddingRoundStageRequirement.ActiveOnly))
            .Should().ThrowAsync<ConflictException>()
            .WithMessage("*Multiple bidding rounds exist*");

        // Explicit Round 2 succeeds; explicit Failed Round 1 succeeds for ReadOnly, fails for ActiveOnly
        (await validator.ResolveAndValidateAsync(projectId, round2.Id, BiddingRoundStageRequirement.ActiveOnly))
            .Id.Should().Be(round2.Id);
        (await validator.ResolveAndValidateAsync(projectId, round1.Id, BiddingRoundStageRequirement.ReadOnly))
            .Id.Should().Be(round1.Id);
        await FluentActions.Invoking(() =>
                validator.ResolveAndValidateAsync(projectId, round1.Id, BiddingRoundStageRequirement.ActiveOnly))
            .Should().ThrowAsync<ConflictException>();
    }

    [Fact]
    public async Task RoundContextValidator_RejectsCrossProjectAndDraftExecutionWrites()
    {
        var (db, uow, tenantId) = CreateContext();
        using var _ = db;

        var projectA = Guid.NewGuid();
        var projectB = Guid.NewGuid();
        var draftRoundA = new BiddingRound
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ProcurementProjectId = projectA,
            RoundNumber = 1,
            Status = BiddingRoundStatus.Draft,
            SnapshotABC = 500_000m
        };
        db.BiddingRounds!.Add(draftRoundA);
        await db.SaveChangesAsync();

        var validator = new BiddingRoundContextValidator(uow);

        // Cross-project round ID -> 404 NotFoundException
        await FluentActions.Invoking(() =>
                validator.ResolveAndValidateAsync(projectB, draftRoundA.Id, BiddingRoundStageRequirement.ReadOnly))
            .Should().ThrowAsync<NotFoundException>();

        // Draft round -> allowed for DraftOnly, rejected for ActiveOnly
        (await validator.ResolveAndValidateAsync(projectA, draftRoundA.Id, BiddingRoundStageRequirement.DraftOnly))
            .Id.Should().Be(draftRoundA.Id);

        await FluentActions.Invoking(() =>
                validator.ResolveAndValidateAsync(projectA, draftRoundA.Id, BiddingRoundStageRequirement.ActiveOnly))
            .Should().ThrowAsync<ConflictException>()
            .WithMessage("*Active*");
    }

    // ── 2. Correction A & C: Schedule Lifecycle Decoupling & Post-Award Milestones ──

    [Fact]
    public async Task LockSchedule_DoesNotActivateRound_AndPostAwardMilestoneCompletesAfterAwardedRound()
    {
        var (db, uow, tenantId) = CreateContext();
        using var _ = db;

        var projectId = Guid.NewGuid();
        var resId = Guid.NewGuid();
        var roundId = Guid.NewGuid();
        var obActId = Guid.NewGuid();
        var noaActId = Guid.NewGuid();

        db.ProcurementProjects!.Add(new ProcurementProject { Id = projectId, TenantId = tenantId, Title = "P1", ABC = 500_000m, Status = "Approved" });
        db.BACResolutions!.Add(new BACResolution { Id = resId, TenantId = tenantId, ProcurementProjectId = projectId, ResolutionNumber = "RES-001", Status = "Approved" });
        db.BiddingRounds!.Add(new BiddingRound { Id = roundId, TenantId = tenantId, ProcurementProjectId = projectId, RoundNumber = 1, Status = BiddingRoundStatus.Draft, SnapshotABC = 500_000m });
        db.ProcurementActivityTypes!.AddRange(
            new ProcurementActivityType { Id = obActId, Name = "Opening", SystemRole = ProcurementActivitySystemRole.SubmissionOpeningOfBids, DisplayOrder = 1, IsActive = true },
            new ProcurementActivityType { Id = noaActId, Name = "NOA", SystemRole = ProcurementActivitySystemRole.NoticeOfAward, DisplayOrder = 2, IsActive = true });

        var obSchedule = new BiddingActivitySchedule
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ProcurementProjectId = projectId,
            BiddingRoundId = roundId,
            BACResolutionId = resId,
            ProcurementActivityTypeId = obActId,
            ScheduleStatus = "draft",
            MilestoneOrder = 1,
            StartDate = DateTime.UtcNow,
            EndDate = DateTime.UtcNow
        };
        var noaSchedule = new BiddingActivitySchedule
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ProcurementProjectId = projectId,
            BiddingRoundId = roundId,
            BACResolutionId = resId,
            ProcurementActivityTypeId = noaActId,
            ScheduleStatus = "draft",
            MilestoneOrder = 2,
            StartDate = DateTime.UtcNow.AddDays(5),
            EndDate = DateTime.UtcNow.AddDays(5)
        };
        db.BiddingActivitySchedules!.AddRange(obSchedule, noaSchedule);
        await db.SaveChangesAsync();

        // Confirm + Lock schedule -> round MUST stay Draft (Correction C)
        (await new ConfirmBiddingScheduleCommandHandler(uow).Handle(new ConfirmBiddingScheduleCommand(resId, "chair"), CancellationToken.None))
            .Succeeded.Should().BeTrue();
        (await new LockBiddingScheduleCommandHandler(uow).Handle(new LockBiddingScheduleCommand(resId, "chair"), CancellationToken.None))
            .Succeeded.Should().BeTrue();

        var round = await db.BiddingRounds!.FirstAsync(r => r.Id == roundId);
        round.Status.Should().Be(BiddingRoundStatus.Draft);

        // Transition round to Awarded (closed)
        round.Status = BiddingRoundStatus.Awarded;
        await db.SaveChangesAsync();

        // Bidding-round milestone (Opening) MUST be blocked on Awarded round
        await FluentActions.Invoking(() =>
                new SetMilestoneCompletionCommandHandler(uow).Handle(
                    new SetMilestoneCompletionCommand(resId, obSchedule.Id, true, "sec"), CancellationToken.None))
            .Should().ThrowAsync<ConflictException>();

        // Post-award milestone (NoticeOfAward) MUST remain completable even after Awarded round (Correction A)
        var noaResult = await new SetMilestoneCompletionCommandHandler(uow).Handle(
            new SetMilestoneCompletionCommand(resId, noaSchedule.Id, true, "sec"), CancellationToken.None);
        noaResult.Succeeded.Should().BeTrue();
    }

    // ── 3. Cross-Round Isolation & SnapshotABC Adoption ──

    [Fact]
    public async Task MultiRound_IsolatesSubmissionsEvaluationsAndSnapshotAbc_BetweenRound1AndRound2()
    {
        var (db, uow, tenantId) = CreateContext();
        using var _ = db;

        var projectId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var round1Id = Guid.NewGuid();
        var round2Id = Guid.NewGuid();
        var sched1Id = Guid.NewGuid();
        var sched2Id = Guid.NewGuid();
        var obActId = Guid.NewGuid();

        // Project ABC was revised to 1,200,000 for Round 2, while Round 1 captured 1,000,000
        db.ProcurementProjects!.Add(new ProcurementProject { Id = projectId, TenantId = tenantId, Title = "Servers", ABC = 1_200_000m, Status = "Posted" });
        db.Suppliers!.Add(new Supplier { Id = supplierId, TenantId = tenantId, Name = "Acme Corp", TINNumber = "111-222-333" });
        db.ProcurementActivityTypes!.Add(new ProcurementActivityType { Id = obActId, Name = "Opening", SystemRole = ProcurementActivitySystemRole.SubmissionOpeningOfBids });
        db.BiddingRounds!.AddRange(
            new BiddingRound { Id = round1Id, TenantId = tenantId, ProcurementProjectId = projectId, RoundNumber = 1, Status = BiddingRoundStatus.Failed, SnapshotABC = 1_000_000m },
            new BiddingRound { Id = round2Id, TenantId = tenantId, ProcurementProjectId = projectId, RoundNumber = 2, Status = BiddingRoundStatus.Active, SnapshotABC = 1_200_000m });
        db.BiddingActivitySchedules!.AddRange(
            new BiddingActivitySchedule { Id = sched1Id, TenantId = tenantId, ProcurementProjectId = projectId, BiddingRoundId = round1Id, ProcurementActivityTypeId = obActId, StartDate = DateTime.UtcNow.AddDays(-10), EndDate = DateTime.UtcNow.AddDays(-5) },
            new BiddingActivitySchedule { Id = sched2Id, TenantId = tenantId, ProcurementProjectId = projectId, BiddingRoundId = round2Id, ProcurementActivityTypeId = obActId, StartDate = DateTime.UtcNow.AddDays(-1), EndDate = DateTime.UtcNow.AddDays(5) });

        // Round 1 submission by Acme Corp (1,050,000 - over Round 1 ABC)
        var sub1 = new BiddingSubmission
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ProcurementProjectId = projectId,
            BiddingRoundId = round1Id,
            SupplierId = supplierId,
            OriginalProposedAmount = 1_050_000m,
            BidOpeningRecord = new BidOpeningRecord
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                BiddingActivityScheduleId = sched1Id,
                Envelope1Result = "Passed",
                Envelope2Opened = true,
                AsReadBidAmount = 1_050_000m,
                OpenedAt = DateTime.UtcNow.AddDays(-5)
            }
        };
        db.BiddingSubmissions!.Add(sub1);
        await db.SaveChangesAsync();

        // Same supplier submits again in Round 2 (1,150,000 - within Round 2 SnapshotABC of 1,200,000)
        var submitHandler = new SubmitBiddingPackageCommandHandler(uow, currentUserService);
        var sub2Res = await submitHandler.Handle(new SubmitBiddingPackageCommand
        {
            ProjectId = projectId,
            BiddingRoundId = round2Id,
            Request = new SubmitBiddingPackageRequest
            {
                SupplierId = supplierId,
                OriginalProposedAmount = 1_150_000m,
                BidSecurityType = "Bid Securing Declaration"
            }
        }, CancellationToken.None);
        sub2Res.Succeeded.Should().BeTrue();

        // Record opening for Round 2 using Round 1 schedule MUST fail
        var openingHandler = new RecordBidOpeningCommandHandler(uow, currentUserService);
        await FluentActions.Invoking(() => openingHandler.Handle(new RecordBidOpeningCommand
        {
            ProjectId = projectId,
            BiddingRoundId = round2Id,
            Request = new RecordBidOpeningRequest
            {
                BiddingSubmissionId = sub2Res.Data,
                BiddingActivityScheduleId = sched1Id, // wrong round!
                Envelope1Result = "Passed",
                Envelope2Opened = true,
                AsReadBidAmount = 1_150_000m
            }
        }, CancellationToken.None)).Should().ThrowAsync<FluentValidation.ValidationException>();

        // Record opening for Round 2 with Round 2 schedule succeeds
        var open2Res = await openingHandler.Handle(new RecordBidOpeningCommand
        {
            ProjectId = projectId,
            BiddingRoundId = round2Id,
            Request = new RecordBidOpeningRequest
            {
                BiddingSubmissionId = sub2Res.Data,
                BiddingActivityScheduleId = sched2Id,
                Envelope1Result = "Passed",
                Envelope2Opened = true,
                AsReadBidAmount = 1_150_000m
            }
        }, CancellationToken.None);
        open2Res.Succeeded.Should().BeTrue();

        // Query Round 1 vs Round 2 submissions -> strictly isolated
        var r1Subs = await new GetProjectBiddingSubmissionsQueryHandler(uow)
            .Handle(new GetProjectBiddingSubmissionsQuery(projectId, round1Id), CancellationToken.None);
        var r2Subs = await new GetProjectBiddingSubmissionsQueryHandler(uow)
            .Handle(new GetProjectBiddingSubmissionsQuery(projectId, round2Id), CancellationToken.None);
        r1Subs.Data.Should().ContainSingle(s => s.Id == sub1.Id && s.RoundNumber == 1);
        r2Subs.Data.Should().ContainSingle(s => s.Id == sub2Res.Data && s.RoundNumber == 2);

        // Evaluate Round 2 using Round 2 SnapshotABC (1,200,000) -> 1,150,000 is Responsive
        var eval2Res = await new EvaluateProjectBidsCommandHandler(uow, currentUserService).Handle(new EvaluateProjectBidsCommand
        {
            ProjectId = projectId,
            BiddingRoundId = round2Id,
            Request = new EvaluateProjectBidsRequest
            {
                AwardCriterion = "LCRB",
                Bidders = [new BidderEvaluationInput { BidOpeningRecordId = open2Res.Data, EvaluatedBidPrice = 1_150_000m, IsResponsive = true }]
            }
        }, CancellationToken.None);
        eval2Res.Succeeded.Should().BeTrue();

        // Round 1 evaluation query reports Round 1 SnapshotABC (1,000,000), Round 2 reports 1,200,000
        var r1EvalDto = await new GetProjectBidEvaluationQueryHandler(uow)
            .Handle(new GetProjectBidEvaluationQuery(projectId, round1Id), CancellationToken.None);
        var r2EvalDto = await new GetProjectBidEvaluationQueryHandler(uow)
            .Handle(new GetProjectBidEvaluationQuery(projectId, round2Id), CancellationToken.None);
        r1EvalDto.Data!.ABC.Should().Be(1_000_000m);
        r2EvalDto.Data!.ABC.Should().Be(1_200_000m);
        r2EvalDto.Data.EvaluatedBids.Single().IsResponsive.Should().BeTrue();

        // Read-only BiddingRounds queries return both rounds accurately
        var listRes = await new GetProjectBiddingRoundsQueryHandler(uow)
            .Handle(new GetProjectBiddingRoundsQuery(projectId), CancellationToken.None);
        listRes.Data.Should().HaveCount(2);
        var detailRes = await new GetBiddingRoundByIdQueryHandler(uow)
            .Handle(new GetBiddingRoundByIdQuery(projectId, round2Id), CancellationToken.None);
        detailRes.Data!.SubmissionCount.Should().Be(1);
        detailRes.Data.HasEvaluation.Should().BeTrue();
    }

    // ── 4. Envelope 2 Cross-Round Confidentiality & EvaluateSupplierApplication Masking ──

    [Fact]
    public async Task Envelope2Guard_IsolatesRounds_RejectsMismatchedSchedules_AndMasksEvaluateApplicationDto()
    {
        var (db, uow, tenantId) = CreateContext();
        using var _ = db;

        var projectId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var round1Id = Guid.NewGuid();
        var round2Id = Guid.NewGuid();
        var sched1Id = Guid.NewGuid();
        var sched2Id = Guid.NewGuid();
        var env2ChecklistId = Guid.NewGuid();
        var r1FileId = Guid.NewGuid();
        var r2FileId = Guid.NewGuid();

        db.ProcurementProjects!.Add(new ProcurementProject { Id = projectId, TenantId = tenantId, Title = "Sealed Test", ABC = 500_000m, Status = "Posted" });
        db.Suppliers!.Add(new Supplier { Id = supplierId, TenantId = tenantId, Name = "Bidder", TINNumber = "555-555-555" });
        db.BiddingRounds!.AddRange(
            new BiddingRound { Id = round1Id, TenantId = tenantId, ProcurementProjectId = projectId, RoundNumber = 1, Status = BiddingRoundStatus.Failed, SnapshotABC = 500_000m },
            new BiddingRound { Id = round2Id, TenantId = tenantId, ProcurementProjectId = projectId, RoundNumber = 2, Status = BiddingRoundStatus.Active, SnapshotABC = 500_000m });
        db.BiddingActivitySchedules!.AddRange(
            new BiddingActivitySchedule { Id = sched1Id, TenantId = tenantId, ProcurementProjectId = projectId, BiddingRoundId = round1Id, ProcurementActivityTypeId = Guid.NewGuid(), StartDate = DateTime.UtcNow, EndDate = DateTime.UtcNow },
            new BiddingActivitySchedule { Id = sched2Id, TenantId = tenantId, ProcurementProjectId = projectId, BiddingRoundId = round2Id, ProcurementActivityTypeId = Guid.NewGuid(), StartDate = DateTime.UtcNow, EndDate = DateTime.UtcNow });
        db.ProjectDocumentChecklists!.Add(new ProjectDocumentChecklist { Id = env2ChecklistId, TenantId = tenantId, ProcurementProjectId = projectId, CustomDocumentName = "Financial Bid", EnvelopeType = 2 });

        var app1Id = Guid.NewGuid();
        var app2Id = Guid.NewGuid();
        db.PublicSupplierApplications!.AddRange(
            new PublicSupplierApplication
            {
                Id = app1Id, TenantId = tenantId, ProcurementProjectId = projectId, BiddingRoundId = round1Id, CompanyName = "Bidder", TinNumber = "555-555-555",
                UploadedDocuments = [new ApplicationUploadedDocument { Id = Guid.NewGuid(), TenantId = tenantId, ApplicationId = app1Id, ChecklistItemId = env2ChecklistId, BlobStorageUrl = $"/files/download/{r1FileId}", OriginalFileName = "r1_fin.pdf" }]
            },
            new PublicSupplierApplication
            {
                Id = app2Id, TenantId = tenantId, ProcurementProjectId = projectId, BiddingRoundId = round2Id, CompanyName = "Bidder", TinNumber = "555-555-555",
                UploadedDocuments = [new ApplicationUploadedDocument { Id = Guid.NewGuid(), TenantId = tenantId, ApplicationId = app2Id, ChecklistItemId = env2ChecklistId, BlobStorageUrl = $"/files/download/{r2FileId}", OriginalFileName = "r2_fin.pdf" }]
            });

        // Round 1: OPENED; Round 2: SEALED
        db.BiddingSubmissions!.AddRange(
            new BiddingSubmission
            {
                Id = Guid.NewGuid(), TenantId = tenantId, ProcurementProjectId = projectId, BiddingRoundId = round1Id, SupplierId = supplierId, PublicSupplierApplicationId = app1Id, OriginalProposedAmount = 450_000m,
                BidOpeningRecord = new BidOpeningRecord { Id = Guid.NewGuid(), TenantId = tenantId, BiddingActivityScheduleId = sched1Id, Envelope1Result = "Passed", Envelope2Opened = true, AsReadBidAmount = 450_000m }
            },
            new BiddingSubmission
            {
                Id = Guid.NewGuid(), TenantId = tenantId, ProcurementProjectId = projectId, BiddingRoundId = round2Id, SupplierId = supplierId, PublicSupplierApplicationId = app2Id, OriginalProposedAmount = 420_000m,
                BidOpeningRecord = new BidOpeningRecord { Id = Guid.NewGuid(), TenantId = tenantId, BiddingActivityScheduleId = sched2Id, Envelope1Result = "Passed", Envelope2Opened = false }
            });

        var r1Meta = new StoredFileMetadata { Id = r1FileId, TenantId = tenantId, LifecycleStatus = FileLifecycleStatus.Permanent, AccessScope = FileAccessScope.BidSubmissionEnvelope2, ConfidentialityLevel = FileConfidentialityLevel.SealedFinancialBid, OwnerResourceType = "ApplicationUploadedDocument", OwnerResourceId = app1Id, ContainerName = "permanent", BlobPath = "r1.pdf", OriginalFileName = "r1_fin.pdf" };
        var r2Meta = new StoredFileMetadata { Id = r2FileId, TenantId = tenantId, LifecycleStatus = FileLifecycleStatus.Permanent, AccessScope = FileAccessScope.BidSubmissionEnvelope2, ConfidentialityLevel = FileConfidentialityLevel.SealedFinancialBid, OwnerResourceType = "ApplicationUploadedDocument", OwnerResourceId = app2Id, ContainerName = "permanent", BlobPath = "r2.pdf", OriginalFileName = "r2_fin.pdf" };
        db.StoredFileMetadata!.AddRange(r1Meta, r2Meta);
        await db.SaveChangesAsync();

        var guard = new EnvelopeConfidentialityGuard(db);

        // Round 1 file allowed; Round 2 file denied even though Round 1 is open
        (await guard.EvaluateFileAccessAsync(r1Meta, tenantId, round1Id)).Allowed.Should().BeTrue();
        (await guard.EvaluateFileAccessAsync(r2Meta, tenantId, round2Id)).Allowed.Should().BeFalse();

        // Requesting Round 1 file with expectedBiddingRoundId = Round 2 MUST fail closed
        (await guard.EvaluateFileAccessAsync(r1Meta, tenantId, round2Id)).Allowed.Should().BeFalse();

        // EvaluateSupplierApplicationCommandHandler MUST mask sealed Round 2 Envelope 2 URL & IsFinancialOpened
        var evalAppRes = await new EvaluateSupplierApplicationCommandHandler(uow, guard).Handle(
            new EvaluateSupplierApplicationCommand
            {
                ProjectId = projectId,
                ApplicationId = app2Id,
                Request = new EvaluateSupplierApplicationRequest { EvaluationStatus = "Passed", Remarks = "Eligible" }
            }, CancellationToken.None);

        evalAppRes.Succeeded.Should().BeTrue();
        evalAppRes.Data!.IsFinancialOpened.Should().BeFalse();
        evalAppRes.Data.TotalBidAmount.Should().BeNull();
        evalAppRes.Data.Documents.Single(d => d.EnvelopeType == 2).Url.Should().BeNull();
    }

    // ── 5. Correction D: BACResolution & NoticeOfAward Strict Linking ──

    [Fact]
    public async Task CreateAwardRecommendation_NeverClaimsNullRoundResolution_AndNoaFailsClosedWhenUnlinkedAcrossMultipleRounds()
    {
        var (db, uow, tenantId) = CreateContext();
        using var _ = db;

        var modeId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var round1Id = Guid.NewGuid();
        var round2Id = Guid.NewGuid();

        db.ProcurementModes!.Add(new ProcurementMode { Id = modeId, Name = "Public Bidding" });
        db.ProcurementProjects!.Add(new ProcurementProject { Id = projectId, TenantId = tenantId, Title = "Project", ProcurementModeId = modeId, ABC = 1_000_000m, Status = "Posted" });
        db.Suppliers!.Add(new Supplier { Id = supplierId, TenantId = tenantId, Name = "Winner", TINNumber = "777-777-777" });
        db.BiddingRounds!.AddRange(
            new BiddingRound { Id = round1Id, TenantId = tenantId, ProcurementProjectId = projectId, RoundNumber = 1, Status = BiddingRoundStatus.Failed, SnapshotABC = 1_000_000m },
            new BiddingRound { Id = round2Id, TenantId = tenantId, ProcurementProjectId = projectId, RoundNumber = 2, Status = BiddingRoundStatus.Active, SnapshotABC = 1_000_000m });

        var nullRoundAwardRes = new BACResolution
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ProcurementProjectId = projectId,
            BiddingRoundId = null, // NULL-round resolution MUST NOT be silently claimed!
            ResolutionType = "award-recommendation",
            ResolutionNumber = "BAC-RES-NULL-001",
            Status = "Approved"
        };
        db.BACResolutions!.Add(nullRoundAwardRes);

        var evalId = Guid.NewGuid();
        var postQualId = Guid.NewGuid();
        db.BiddingEvaluations!.Add(new BiddingEvaluation
        {
            Id = evalId,
            TenantId = tenantId,
            ProcurementProjectId = projectId,
            BiddingRoundId = round2Id,
            AwardCriterion = "LCRB",
            Status = "Completed",
            EvaluatedBids =
            [
                new BiddingEvaluatedBid
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    BiddingEvaluationId = evalId,
                    BidOpeningRecordId = Guid.NewGuid(),
                    SupplierId = supplierId,
                    EvaluatedBidPrice = 900_000m,
                    Rank = 1,
                    Status = "Passed_PostQual",
                    IsResponsive = true,
                    PostQualification = new BiddingPostQualification { Id = postQualId, TenantId = tenantId, Passed = true, Status = "Passed" }
                }
            ]
        });
        await db.SaveChangesAsync();

        var recRes = await new CreateBiddingAwardRecommendationCommandHandler(uow, currentUserService).Handle(
            new CreateBiddingAwardRecommendationCommand
            {
                ProjectId = projectId,
                BiddingRoundId = round2Id,
                Request = new CreateBiddingAwardRecommendationRequest { BiddingPostQualificationId = postQualId, Remarks = "LCRB" }
            }, CancellationToken.None);
        recRes.Succeeded.Should().BeTrue();

        // NULL-round resolution MUST remain unlinked (Correction D)
        var reloadedNullRes = await db.BACResolutions!.FirstAsync(r => r.Id == nullRoundAwardRes.Id);
        reloadedNullRes.BiddingAwardRecommendationId.Should().BeNull();
        reloadedNullRes.BiddingRoundId.Should().BeNull();

        // NOA creation using unlinked NULL-round resolution on a multi-round project MUST fail closed
        var noaRes = await new CreateNoticeOfAwardCommandHandler(uow).Handle(
            new CreateNoticeOfAwardCommand(
                new CreateNoticeOfAwardRequest(
                    nullRoundAwardRes.Id,
                    DateOnly.FromDateTime(DateTime.UtcNow),
                    DateOnly.FromDateTime(DateTime.UtcNow),
                    "Test NOA",
                    NoticeOfAwardType.GoodsAndServices),
                Guid.NewGuid(),
                "chair"),
            CancellationToken.None);
        noaRes.Succeeded.Should().BeFalse();
        noaRes.Message.Should().Contain("multiple bidding rounds");
    }

    // ── 6. Non-Competitive Portal Posting & Round-Scoped Schedule Regeneration / Cascade ──

    [Fact]
    public async Task NonCompetitivePortalPost_KeepsBiddingRoundIdNull_AndRound2RegeneratePreservesRound1()
    {
        var (db, uow, tenantId) = CreateContext();
        using var _ = db;

        var svpModeId = Guid.NewGuid();
        var svpProjectId = Guid.NewGuid();
        var apActId = Guid.NewGuid();

        db.ProcurementModes!.Add(new ProcurementMode { Id = svpModeId, Name = "Small Value Procurement (SVP)" });
        db.ProcurementActivityTypes!.Add(new ProcurementActivityType { Id = apActId, Name = "Posting", SystemRole = ProcurementActivitySystemRole.AdvertisementPosting, DisplayOrder = 1, IsActive = true });
        db.ProcurementProjects!.Add(new ProcurementProject
        {
            Id = svpProjectId,
            TenantId = tenantId,
            Title = "SVP Office Supplies",
            ProcurementModeId = svpModeId,
            ABC = 50_000m,
            Status = "Approved",
            ChecklistConfirmed = true
        });
        await db.SaveChangesAsync();

        // Non-competitive SVP project posts cleanly without requiring a BiddingRound
        var postRes = await new PostProcurementProjectToPublicPortalCommandHandler(uow)
            .Handle(new PostProcurementProjectToPublicPortalCommand(svpProjectId), CancellationToken.None);
        postRes.Succeeded.Should().BeTrue();
        var svpSched = await db.BiddingActivitySchedules!.FirstAsync(s => s.ProcurementProjectId == svpProjectId);
        svpSched.BiddingRoundId.Should().BeNull();

        // Multi-round competitive project: Regenerating Round 2 preserves Round 1 schedules
        var compProjectId = Guid.NewGuid();
        var compResId = Guid.NewGuid();
        var r1Id = Guid.NewGuid();
        var r2Id = Guid.NewGuid();
        db.ProcurementProjects!.Add(new ProcurementProject { Id = compProjectId, TenantId = tenantId, Title = "Competitive", ABC = 2_000_000m, Status = "Approved" });
        db.BACResolutions!.Add(new BACResolution { Id = compResId, TenantId = tenantId, ProcurementProjectId = compProjectId, ResolutionNumber = "RES-COMP-1", Status = "Approved" });
        db.BiddingRounds!.AddRange(
            new BiddingRound { Id = r1Id, TenantId = tenantId, ProcurementProjectId = compProjectId, RoundNumber = 1, Status = BiddingRoundStatus.Failed, SnapshotABC = 2_000_000m },
            new BiddingRound { Id = r2Id, TenantId = tenantId, ProcurementProjectId = compProjectId, RoundNumber = 2, Status = BiddingRoundStatus.Draft, SnapshotABC = 2_000_000m });
        var r1Sched = new BiddingActivitySchedule { Id = Guid.NewGuid(), TenantId = tenantId, ProcurementProjectId = compProjectId, BiddingRoundId = r1Id, BACResolutionId = compResId, ProcurementActivityTypeId = apActId, ScheduleStatus = "locked", MilestoneOrder = 1, StartDate = DateTime.UtcNow.AddDays(-20), EndDate = DateTime.UtcNow.AddDays(-15) };
        var r2Sched = new BiddingActivitySchedule { Id = Guid.NewGuid(), TenantId = tenantId, ProcurementProjectId = compProjectId, BiddingRoundId = r2Id, BACResolutionId = compResId, ProcurementActivityTypeId = apActId, ScheduleStatus = "draft", MilestoneOrder = 1, StartDate = DateTime.UtcNow.AddDays(1), EndDate = DateTime.UtcNow.AddDays(2) };
        db.BiddingActivitySchedules!.AddRange(r1Sched, r2Sched);
        await db.SaveChangesAsync();

        var regenRes = await new RegenerateBiddingScheduleCommandHandler(uow).Handle(
            new RegenerateBiddingScheduleCommand(compResId, "2026-06-01", "goods", "sec", r2Id), CancellationToken.None);
        regenRes.Succeeded.Should().BeTrue();

        // Round 1 schedule MUST still exist untouched!
        (await db.BiddingActivitySchedules!.AnyAsync(s => s.Id == r1Sched.Id)).Should().BeTrue();
        (await db.BiddingActivitySchedules!.AnyAsync(s => s.BiddingRoundId == r2Id)).Should().BeTrue();
    }
}

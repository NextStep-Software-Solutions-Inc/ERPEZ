using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dashboard.Application.UnitTests.Features.Procurement.BidEvaluations;
using Dashboard.Application.UnitTests.Features.Procurement.NoticeOfAwards;
using ERPEZ.Application.Features.Procurement.BidEvaluations.Commands.EvaluateProjectBids;
using ERPEZ.Application.Features.Procurement.BidEvaluations.Queries.GetProjectBidEvaluation;
using ERPEZ.Application.Features.Procurement.BidEvaluations.Queries.GetProjectBiddingSubmissions;
using ERPEZ.Application.Features.Procurement.BiddingActivitySchedules.Commands.CreateBiddingActivitySchedule;
using ERPEZ.Application.Features.Procurement.BiddingActivitySchedules.Commands.UpdateBiddingActivitySchedule;
using ERPEZ.Application.Features.Procurement.BiddingRounds.Commands.ActivateBiddingRound;
using ERPEZ.Application.Features.Procurement.BiddingRounds.Queries.GetBiddingRoundById;
using ERPEZ.Application.Features.Procurement.BiddingSchedules.Commands.ConfirmBiddingSchedule;
using ERPEZ.Application.Features.Procurement.BiddingSchedules.Commands.GenerateBiddingSchedule;
using ERPEZ.Application.Features.Procurement.BiddingSchedules.Commands.LockBiddingSchedule;
using ERPEZ.Application.Features.Procurement.BiddingSchedules.Commands.RegenerateBiddingSchedule;
using ERPEZ.Application.Features.Procurement.BiddingSchedules.Commands.SetMilestoneCompletion;
using ERPEZ.Application.Features.Procurement.BiddingSchedules.Queries.GetAllBiddingSchedules;
using ERPEZ.Application.Features.Procurement.NoticeOfAwards.Commands.CreateNoticeOfAward;
using ERPEZ.Application.Features.Procurement.NoticeOfAwards.Queries.GetAvailableAwardBacResolutions;
using ERPEZ.Application.Features.Procurement.Projects.Commands.EvaluateSupplierApplication;
using ERPEZ.Application.Features.Procurement.Projects.Commands.PostProcurementProjectToPublicPortal;
using ERPEZ.Application.Features.Procurement.SupplierPortal.Commands.SubmitPublicApplication;
using ERPEZ.Application.Features.Procurement.SupplierPortal.Commands.ValidatePublicApplication;
using ERPEZ.Application.Features.Procurement.SupplierPortal.Queries.GetPublicApplicationStatus;
using ERPEZ.Application.Features.Procurement.SupplierPortal.Queries.GetPublicProjectDetail;
using ERPEZ.Application.Interfaces;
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
using ERPEZ.Shared.Interfaces;
using ERPEZ.Shared.Middlewares;
using ERPEZ.Application.Options;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace Dashboard.Application.UnitTests.Features.Procurement.BiddingRounds;

/// <summary>
/// Phase A.2.1b regression tests covering all 4 Critical, 4 High, 3 Medium, 2 Low findings
/// and all 11 acceptance-review coverage gaps.
/// </summary>
public class PhaseA21bRemediationTests
{
    private readonly TestCurrentUserService currentUserService = new();

    private static ApplicationDbContext CreateDbWithTenant(string dbName, Guid? tenantId)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;
        var tenantCtx = new Mock<ITenantRequestContext>();
        tenantCtx.Setup(t => t.TenantId).Returns(tenantId);
        return new ApplicationDbContext(options, tenantCtx.Object);
    }

    // ── C-1: Explicit Round 1 Activation + Invalid Activation Rejection ──

    [Fact]
    public async Task C1_ActivateBiddingRound_EnforcesPrerequisites_AndUnblocksCompetitivePortalPost()
    {
        using var db = NoticeOfAwardTestHelpers.CreateInMemoryDbContext();
        var uow = NoticeOfAwardTestHelpers.CreateUnitOfWork(db);

        var modeId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var resId = Guid.NewGuid();
        var round1Id = Guid.NewGuid();
        var apActId = Guid.NewGuid();

        db.ProcurementModes!.Add(new ProcurementMode { Id = modeId, Name = "Public Bidding" });
        db.ProcurementActivityTypes!.Add(new ProcurementActivityType { Id = apActId, Name = "Posting", SystemRole = ProcurementActivitySystemRole.AdvertisementPosting, DisplayOrder = 1, IsActive = true });
        db.ProcurementProjects!.Add(new ProcurementProject
        {
            Id = projectId,
            Title = "Competitive Server Project",
            ProcurementModeId = modeId,
            ABC = 1_000_000m,
            Status = "Draft",
            ChecklistConfirmed = true
        });
        db.BACResolutions!.Add(new BACResolution { Id = resId, ProcurementProjectId = projectId, ResolutionNumber = "RES-ACT-1", Status = "Approved" });
        db.BiddingRounds!.Add(new BiddingRound
        {
            Id = round1Id,
            ProcurementProjectId = projectId,
            RoundNumber = 1,
            Status = BiddingRoundStatus.Draft,
            SnapshotABC = 1_000_000m,
            SnapshotProcurementModeId = modeId,
            SnapshotProcurementModeName = "Public Bidding"
        });
        await db.SaveChangesAsync();

        var activateHandler = new ActivateBiddingRoundCommandHandler(uow, currentUserService);

        // 1. Project still Draft -> rejected with ConflictException (409)
        await FluentActions.Invoking(() => activateHandler.Handle(new ActivateBiddingRoundCommand(projectId, round1Id), CancellationToken.None))
            .Should().ThrowAsync<ConflictException>()
            .WithMessage("*Approved*");

        // 2. Approve project, but no schedule exists yet -> rejected
        var proj = await db.ProcurementProjects!.FirstAsync(p => p.Id == projectId);
        proj.Status = "Approved";
        await db.SaveChangesAsync();

        await FluentActions.Invoking(() => activateHandler.Handle(new ActivateBiddingRoundCommand(projectId, round1Id), CancellationToken.None))
            .Should().ThrowAsync<ConflictException>()
            .WithMessage("*bidding schedule*");

        // 3. Add draft schedule (not yet confirmed/locked) -> rejected
        var sched = new BiddingActivitySchedule
        {
            Id = Guid.NewGuid(),
            ProcurementProjectId = projectId,
            BiddingRoundId = round1Id,
            BACResolutionId = resId,
            ProcurementActivityTypeId = apActId,
            ScheduleStatus = "draft",
            MilestoneOrder = 1,
            StartDate = DateTime.UtcNow,
            EndDate = DateTime.UtcNow.AddDays(7)
        };
        db.BiddingActivitySchedules!.Add(sched);
        await db.SaveChangesAsync();

        await FluentActions.Invoking(() => activateHandler.Handle(new ActivateBiddingRoundCommand(projectId, round1Id), CancellationToken.None))
            .Should().ThrowAsync<ConflictException>()
            .WithMessage("*confirmed or locked*");

        // 4. Confirm schedule -> round STILL Draft (no implicit activation), then explicit activate succeeds
        (await new ConfirmBiddingScheduleCommandHandler(uow).Handle(new ConfirmBiddingScheduleCommand(resId, "chair"), CancellationToken.None))
            .Succeeded.Should().BeTrue();
        (await db.BiddingRounds!.FirstAsync(r => r.Id == round1Id)).Status.Should().Be(BiddingRoundStatus.Draft);

        var actRes = await activateHandler.Handle(new ActivateBiddingRoundCommand(projectId, round1Id), CancellationToken.None);
        actRes.Succeeded.Should().BeTrue();
        actRes.Data!.Status.Should().Be(BiddingRoundStatus.Active);
        actRes.Data.ActivatedBy.Should().Be(currentUserService.Name);
        actRes.Data.ActivatedAtUtc.Should().NotBeNull();

        // 5. Re-activating an already Active round -> rejected with ConflictException
        await FluentActions.Invoking(() => activateHandler.Handle(new ActivateBiddingRoundCommand(projectId, round1Id), CancellationToken.None))
            .Should().ThrowAsync<ConflictException>();

        // 6. Now competitive portal posting succeeds!
        var postRes = await new PostProcurementProjectToPublicPortalCommandHandler(uow)
            .Handle(new PostProcurementProjectToPublicPortalCommand(projectId, round1Id), CancellationToken.None);
        postRes.Succeeded.Should().BeTrue();
    }

    // ── C-2: Non-Competitive SVP/Shopping Application Submission & Evaluation ──

    [Fact]
    public async Task C2_NonCompetitiveSvpApplication_SubmitsWithNullRoundId_AndEvaluatesWithoutBiddingRound()
    {
        using var db = NoticeOfAwardTestHelpers.CreateInMemoryDbContext();
        var uow = NoticeOfAwardTestHelpers.CreateUnitOfWork(db);

        var svpMode = new ProcurementMode { Id = Guid.NewGuid(), Name = "Small Value Procurement (SVP)" };
        var projectId = Guid.NewGuid();
        var checklistId = Guid.NewGuid();
        var fileId = Guid.NewGuid();

        db.ProcurementModes!.Add(svpMode);
        db.ProcurementProjects!.Add(new ProcurementProject
        {
            Id = projectId,
            Title = "SVP Supplies",
            ProcurementModeId = svpMode.Id,
            ProcurementMode = svpMode,
            ABC = 50_000m,
            Status = "Posted"
        });
        db.ProjectDocumentChecklists!.Add(new ProjectDocumentChecklist
        {
            Id = checklistId,
            ProcurementProjectId = projectId,
            CustomDocumentName = "Quotation",
            EnvelopeType = 1,
            IsRequired = true,
            OrderIndex = 1
        });
        await db.SaveChangesAsync();

        var storageMock = new Mock<IFileStorageService>();
        storageMock.Setup(s => s.PromoteFileAsync(fileId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(("/files/download/" + fileId, "quote.pdf"));

        var submitHandler = new SubmitPublicApplicationCommandHandler(uow, storageMock.Object);
        var submitRes = await submitHandler.Handle(new SubmitPublicApplicationCommand(
            projectId,
            "SVP Vendor",
            "Ana Cruz",
            "ana@svp.test",
            "09171234567",
            "999-888-777",
            "Cebu",
            [new ApplicationDocumentUploadItem(checklistId, fileId)],
            ProposedBidAmount: 45_000m), CancellationToken.None);

        submitRes.Succeeded.Should().BeTrue();
        var savedApp = await db.PublicSupplierApplications!.FirstAsync(a => a.Id == submitRes.Data);
        savedApp.BiddingRoundId.Should().BeNull("non-competitive applications must store NULL BiddingRoundId, not Guid.Empty");

        // Duplicate TIN on the same non-competitive project is rejected
        await FluentActions.Invoking(() => submitHandler.Handle(new SubmitPublicApplicationCommand(
            projectId, "SVP Vendor", "Ana Cruz", "ana@svp.test", "09171234567", "999-888-777", "Cebu",
            [new ApplicationDocumentUploadItem(checklistId, fileId)], ProposedBidAmount: 44_000m), CancellationToken.None))
            .Should().ThrowAsync<FluentValidation.ValidationException>()
            .WithMessage("*TIN*");

        // Evaluating non-competitive application succeeds without requiring a BiddingRound (C-2 + L-2)
        var evalRes = await new EvaluateSupplierApplicationCommandHandler(uow, new EnvelopeConfidentialityGuard(db)).Handle(new EvaluateSupplierApplicationCommand
        {
            ProjectId = projectId,
            ApplicationId = savedApp.Id,
            Request = new EvaluateSupplierApplicationRequest { EvaluationStatus = "Passed", Remarks = "Compliant" }
        }, CancellationToken.None);
        evalRes.Succeeded.Should().BeTrue();
        evalRes.Data!.BiddingRoundId.Should().BeNull();
    }

    // ── C-3: Post-Award Schedule Confirm, Lock, Complete, Regenerate, GetAll ──

    [Fact]
    public async Task C3_PostAwardMilestones_ConfirmLockCompleteRegenerateAndGroupCleanly()
    {
        using var db = NoticeOfAwardTestHelpers.CreateInMemoryDbContext();
        var uow = NoticeOfAwardTestHelpers.CreateUnitOfWork(db);

        var projectId = Guid.NewGuid();
        var resId = Guid.NewGuid();
        var round1Id = Guid.NewGuid();
        var apAct = new ProcurementActivityType { Id = Guid.NewGuid(), Name = "IB Posting", SystemRole = ProcurementActivitySystemRole.AdvertisementPosting, DisplayOrder = 1, IsActive = true, MilestoneKey = "ib-posting" };
        var obAct = new ProcurementActivityType { Id = Guid.NewGuid(), Name = "Bid Opening", SystemRole = ProcurementActivitySystemRole.SubmissionOpeningOfBids, DisplayOrder = 2, IsActive = true, MilestoneKey = "bid-submission-opening" };
        var noaAct = new ProcurementActivityType { Id = Guid.NewGuid(), Name = "NOA", SystemRole = ProcurementActivitySystemRole.NoticeOfAward, DisplayOrder = 3, IsActive = true, MilestoneKey = "notice-of-award" };
        var csAct = new ProcurementActivityType { Id = Guid.NewGuid(), Name = "Contract Signing", SystemRole = ProcurementActivitySystemRole.ContractSigning, DisplayOrder = 4, IsActive = true, MilestoneKey = "contract-signing" };
        var ntpAct = new ProcurementActivityType { Id = Guid.NewGuid(), Name = "NTP", SystemRole = ProcurementActivitySystemRole.NoticeToProceed, DisplayOrder = 5, IsActive = true, MilestoneKey = "notice-to-proceed" };

        db.ProcurementProjects!.Add(new ProcurementProject { Id = projectId, Title = "Schedule Test", ABC = 1_000_000m, Status = "Approved" });
        db.BACResolutions!.Add(new BACResolution { Id = resId, ProcurementProjectId = projectId, ResolutionNumber = "RES-SCH-1", Status = "Approved" });
        db.BiddingRounds!.Add(new BiddingRound { Id = round1Id, ProcurementProjectId = projectId, RoundNumber = 1, Status = BiddingRoundStatus.Draft, SnapshotABC = 1_000_000m });
        db.ProcurementActivityTypes!.AddRange(apAct, obAct, noaAct, csAct, ntpAct);
        await db.SaveChangesAsync();

        // 1. Generate schedule -> 2 round milestones (BiddingRoundId = round1Id) + 3 post-award (BiddingRoundId = null)
        var genRes = await new GenerateBiddingScheduleCommandHandler(uow).Handle(
            new GenerateBiddingScheduleCommand(resId, "RES-SCH-1", "2026-07-01", "goods", "sec", round1Id), CancellationToken.None);
        genRes.Succeeded.Should().BeTrue();
        genRes.Data!.Milestones.Should().HaveCount(5);

        // 2. Regenerate schedule -> ZERO duplicate post-award rows leaked
        var regenRes = await new RegenerateBiddingScheduleCommandHandler(uow).Handle(
            new RegenerateBiddingScheduleCommand(resId, "2026-07-06", "goods", "sec", round1Id), CancellationToken.None);
        regenRes.Succeeded.Should().BeTrue();
        (await db.BiddingActivitySchedules!.CountAsync(s => s.ProcurementProjectId == projectId && !s.IsDeleted)).Should().Be(5);

        // 3. GetAllBiddingSchedules -> ONE schedule card (not split into two cards!)
        var allRes = await new GetAllBiddingSchedulesQueryHandler(uow).Handle(new GetAllBiddingSchedulesQuery(), CancellationToken.None);
        allRes.Data.Should().ContainSingle();
        allRes.Data![0].Milestones.Should().HaveCount(5);

        // 4. Confirm & Lock -> BOTH round milestones AND post-award milestones are confirmed & locked
        (await new ConfirmBiddingScheduleCommandHandler(uow).Handle(new ConfirmBiddingScheduleCommand(resId, "chair"), CancellationToken.None))
            .Data!.Milestones.Should().HaveCount(5);
        (await new LockBiddingScheduleCommandHandler(uow).Handle(new LockBiddingScheduleCommand(resId, "chair"), CancellationToken.None))
            .Data!.Milestones.Should().HaveCount(5);

        var allRows = await db.BiddingActivitySchedules!.Where(s => s.ProcurementProjectId == projectId).ToListAsync();
        allRows.Should().OnlyContain(s => s.ScheduleStatus == "locked" && s.IsLocked);

        // 5. Mark Round 1 Awarded -> Post-award milestones (NOA, CS, NTP) MUST still complete cleanly!
        var round = await db.BiddingRounds!.FirstAsync(r => r.Id == round1Id);
        round.Status = BiddingRoundStatus.Awarded;
        await db.SaveChangesAsync();

        var noaRow = allRows.Single(s => s.ProcurementActivityTypeId == noaAct.Id);
        var compRes = await new SetMilestoneCompletionCommandHandler(uow).Handle(
            new SetMilestoneCompletionCommand(resId, noaRow.Id, true, "sec"), CancellationToken.None);
        compRes.Succeeded.Should().BeTrue();
        compRes.Data!.Milestones.Should().HaveCount(5);
    }

    // ── C-4: GlobalExceptionHandler Maps Round Validator Errors to 409/404 (Not 500) ──

    [Fact]
    public async Task C4_GlobalExceptionHandler_MapsRoundContextConflictsTo409_AndNotFoundTo404()
    {
        var handler = new GlobalExceptionHandler();

        var conflictCtx = new DefaultHttpContext { Response = { Body = new MemoryStream() } };
        await handler.TryHandleAsync(conflictCtx, new ConflictException("Multiple bidding rounds exist."), CancellationToken.None);
        conflictCtx.Response.StatusCode.Should().Be(StatusCodes.Status409Conflict);

        var notFoundCtx = new DefaultHttpContext { Response = { Body = new MemoryStream() } };
        await handler.TryHandleAsync(notFoundCtx, new NotFoundException("Bidding round not found."), CancellationToken.None);
        notFoundCtx.Response.StatusCode.Should().Be(StatusCodes.Status404NotFound);
    }

    // ── H-1: Anonymous Status & Duplicate-TIN Checks When CurrentTenantId == null ──

    [Fact]
    public async Task H1_AnonymousPublicStatusAndDuplicateChecks_WorkWhenCurrentTenantIdIsNull()
    {
        var dbName = $"anon-status-{Guid.NewGuid()}";
        var tenantA = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var roundId = Guid.NewGuid();
        var appId = Guid.NewGuid();

        using (var seedDb = CreateDbWithTenant(dbName, tenantA))
        {
            seedDb.ProcurementProjects!.Add(new ProcurementProject { Id = projectId, TenantId = tenantA, Title = "Public Project", Status = "Posted", ABC = 500_000m });
            seedDb.BiddingRounds!.Add(new BiddingRound { Id = roundId, TenantId = tenantA, ProcurementProjectId = projectId, RoundNumber = 1, Status = BiddingRoundStatus.Active, SnapshotABC = 500_000m });
            seedDb.PublicSupplierApplications!.Add(new PublicSupplierApplication
            {
                Id = appId,
                TenantId = tenantA,
                ProcurementProjectId = projectId,
                BiddingRoundId = roundId,
                CompanyName = "Anon Bidder",
                ContactPerson = "Maria Clara",
                EmailAddress = "maria@bidder.ph",
                TinNumber = "123-456-789",
                Status = "Submitted",
                SubmittedAt = DateTime.UtcNow
            });
            await seedDb.SaveChangesAsync();
        }

        // Anonymous request context: CurrentTenantId == null
        using var anonDb = CreateDbWithTenant(dbName, tenantId: null);
        var anonUow = NoticeOfAwardTestHelpers.CreateUnitOfWork(anonDb);

        var statusRes = await new GetPublicApplicationStatusQueryHandler(anonUow)
            .Handle(new GetPublicApplicationStatusQuery(appId, "123456789"), CancellationToken.None);
        statusRes.Succeeded.Should().BeTrue();
        statusRes.Data!.BiddingRoundId.Should().Be(roundId);
        statusRes.Data.RoundNumber.Should().Be(1);

        // Tenant-scoped duplicate-TIN check works even when CurrentTenantId == null
        (await anonUow.PublicSupplierApplicationRepository.ExistsInRoundAsync(tenantA, roundId, "123-456-789"))
            .Should().BeTrue();
        (await anonUow.PublicSupplierApplicationRepository.ExistsInRoundAsync(Guid.NewGuid(), roundId, "123-456-789"))
            .Should().BeFalse();
    }

    // ── H-2: Multi-Round Public Portal Context & Round Verification ──

    [Fact]
    public async Task H2_PublicPortal_ExposesActiveRound_AndValidatesExplicitRoundIdOnMultiRoundProject()
    {
        using var db = NoticeOfAwardTestHelpers.CreateInMemoryDbContext();
        var uow = NoticeOfAwardTestHelpers.CreateUnitOfWork(db);

        var mode = new ProcurementMode { Id = Guid.NewGuid(), Name = "Public Bidding" };
        var projectId = Guid.NewGuid();
        var round1Id = Guid.NewGuid();
        var round2Id = Guid.NewGuid();

        db.ProcurementModes!.Add(mode);
        db.ProcurementProjects!.Add(new ProcurementProject { Id = projectId, Title = "Multi-Round Public", ProcurementModeId = mode.Id, ProcurementMode = mode, ABC = 2_000_000m, Status = "Posted" });
        db.BiddingRounds!.AddRange(
            new BiddingRound { Id = round1Id, ProcurementProjectId = projectId, RoundNumber = 1, Status = BiddingRoundStatus.Failed, SnapshotABC = 1_800_000m, SnapshotProcurementModeName = "Public Bidding" },
            new BiddingRound { Id = round2Id, ProcurementProjectId = projectId, RoundNumber = 2, Status = BiddingRoundStatus.Active, SnapshotABC = 2_000_000m, SnapshotProcurementModeName = "Public Bidding" });
        db.BiddingDocuments!.Add(new BiddingDocument { Id = Guid.NewGuid(), ProcurementProjectId = projectId, BiddingRoundId = round2Id, Status = "Posted" });
        await db.SaveChangesAsync();

        var detailRes = await new GetPublicProjectDetailQueryHandler(uow).Handle(new GetPublicProjectDetailQuery(projectId), CancellationToken.None);
        detailRes.Data!.BiddingRoundId.Should().Be(round2Id);
        detailRes.Data.RoundNumber.Should().Be(2);

        var validateHandler = new ValidatePublicApplicationCommandHandler(uow);

        // Failed Round 1 rejected
        await FluentActions.Invoking(() => validateHandler.Handle(new ValidatePublicApplicationCommand(
            projectId, "Bidder", "Rep", "b@b.ph", "0917", "111-111-111", "Manila", [], ProposedBidAmount: 1_500_000m, BiddingRoundId: round1Id), CancellationToken.None))
            .Should().ThrowAsync<ConflictException>();

        // Active Round 2 accepted
        var valRes = await validateHandler.Handle(new ValidatePublicApplicationCommand(
            projectId, "Bidder", "Rep", "b@b.ph", "0917", "111-111-111", "Manila", [], ProposedBidAmount: 1_950_000m, BiddingRoundId: round2Id), CancellationToken.None);
        valRes.Succeeded.Should().BeTrue();
    }

    // ── H-3: Envelope 2 Fail-Closed (Deleted Schedule & Sealed Evaluation Rejection) ──

    [Fact]
    public async Task H3_SoftDeletedSchedule_FailsClosedAcrossDtosAndGuard_AndEvaluateRejectsSealedEnvelope2()
    {
        using var db = NoticeOfAwardTestHelpers.CreateInMemoryDbContext();
        var uow = NoticeOfAwardTestHelpers.CreateUnitOfWork(db);

        var projectId = Guid.NewGuid();
        var roundId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var schedId = Guid.NewGuid();
        var subId = Guid.NewGuid();
        var openId = Guid.NewGuid();

        db.ProcurementProjects!.Add(new ProcurementProject { Id = projectId, Title = "Sealed Eval Test", ABC = 500_000m, Status = "Posted" });
        db.BiddingRounds!.Add(new BiddingRound { Id = roundId, ProcurementProjectId = projectId, RoundNumber = 1, Status = BiddingRoundStatus.Active, SnapshotABC = 500_000m });
        db.Suppliers!.Add(new Supplier { Id = supplierId, Name = "Sealed Bidder", TINNumber = "222-333-444" });
        db.BiddingActivitySchedules!.Add(new BiddingActivitySchedule { Id = schedId, ProcurementProjectId = projectId, BiddingRoundId = roundId, ProcurementActivityTypeId = Guid.NewGuid(), StartDate = DateTime.UtcNow, EndDate = DateTime.UtcNow });
        db.BiddingSubmissions!.Add(new BiddingSubmission
        {
            Id = subId,
            ProcurementProjectId = projectId,
            BiddingRoundId = roundId,
            SupplierId = supplierId,
            OriginalProposedAmount = 450_000m,
            BidOpeningRecord = new BidOpeningRecord
            {
                Id = openId,
                BiddingSubmissionId = subId,
                BiddingActivityScheduleId = schedId,
                Envelope1Result = "Passed",
                Envelope2Opened = false // SEALED!
            }
        });
        await db.SaveChangesAsync();

        // 1. EvaluateProjectBids MUST reject sealed Envelope 2 even when Envelope1Result == "Passed"
        await FluentActions.Invoking(() => new EvaluateProjectBidsCommandHandler(uow, currentUserService).Handle(
            new EvaluateProjectBidsCommand
            {
                ProjectId = projectId,
                BiddingRoundId = roundId,
                Request = new EvaluateProjectBidsRequest
                {
                    AwardCriterion = "LCRB",
                    Bidders = [new BidderEvaluationInput { BidOpeningRecordId = openId, EvaluatedBidPrice = 450_000m, IsResponsive = true }]
                }
            }, CancellationToken.None))
            .Should().ThrowAsync<FluentValidation.ValidationException>();

        // 2. Open Envelope 2, then soft-delete the linked schedule -> EvaluateOpeningRecord & DTOs MUST fail closed!
        var opening = await db.BidOpeningRecords!.FirstAsync(o => o.Id == openId);
        opening.Envelope2Opened = true;
        opening.AsReadBidAmount = 450_000m;
        var sched = await db.BiddingActivitySchedules!.FirstAsync(s => s.Id == schedId);
        sched.IsDeleted = true;
        await db.SaveChangesAsync();

        var guard = new EnvelopeConfidentialityGuard(db);
        var subsRes = await new GetProjectBiddingSubmissionsQueryHandler(uow, guard)
            .Handle(new GetProjectBiddingSubmissionsQuery(projectId, roundId), CancellationToken.None);
        var dto = subsRes.Data!.Single();
        dto.IsFinancialOpened.Should().BeFalse("soft-deleted schedule must fail closed");
        dto.OriginalProposedAmount.Should().BeNull();
        dto.OpeningRecord!.AsReadBidAmount.Should().BeNull();
    }

    // ── H-4, M-1, M-2, M-3 & Cross-Tenant Isolation ──

    [Fact]
    public async Task H4_M1_M2_M3_AndCrossTenant_EnforceStrictRoundBoundaries()
    {
        var dbName = $"h4-m1-m2-m3-{Guid.NewGuid()}";
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();

        using var db = CreateDbWithTenant(dbName, tenantA);
        var uow = NoticeOfAwardTestHelpers.CreateUnitOfWork(db);

        var modeId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var r1Id = Guid.NewGuid();
        var r2Id = Guid.NewGuid();
        var actTypeId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();

        db.ProcurementModes!.Add(new ProcurementMode { Id = modeId, Name = "Public Bidding" });
        db.ProcurementActivityTypes!.Add(new ProcurementActivityType { Id = actTypeId, Name = "Opening", SystemRole = ProcurementActivitySystemRole.SubmissionOpeningOfBids, IsActive = true });
        db.Suppliers!.Add(new Supplier { Id = supplierId, TenantId = tenantA, Name = "Winner Corp" });
        db.ProcurementProjects!.Add(new ProcurementProject { Id = projectId, TenantId = tenantA, Title = "Multi", ProcurementModeId = modeId, ABC = 1_000_000m, Status = "Posted" });
        db.BiddingRounds!.AddRange(
            new BiddingRound { Id = r1Id, TenantId = tenantA, ProcurementProjectId = projectId, RoundNumber = 1, Status = BiddingRoundStatus.Failed, SnapshotABC = 1_000_000m },
            new BiddingRound { Id = r2Id, TenantId = tenantA, ProcurementProjectId = projectId, RoundNumber = 2, Status = BiddingRoundStatus.Active, SnapshotABC = 1_000_000m });

        // Unlinked NULL-round BAC Resolution + Round 2 Award Recommendation
        var nullRes = new BACResolution { Id = Guid.NewGuid(), TenantId = tenantA, ProcurementProjectId = projectId, BiddingRoundId = null, ResolutionNumber = "RES-NULL-1", Status = "Approved" };
        var r2Res = new BACResolution { Id = Guid.NewGuid(), TenantId = tenantA, ProcurementProjectId = projectId, BiddingRoundId = r2Id, ResolutionType = "award-recommendation", ResolutionNumber = "RES-R2-001", Status = "Approved" };
        var awardRecId = Guid.NewGuid();
        db.BiddingAwardRecommendations!.Add(new BiddingAwardRecommendation { Id = awardRecId, TenantId = tenantA, ProcurementProjectId = projectId, BiddingRoundId = r2Id, WinningSupplierId = supplierId, BiddingPostQualificationId = Guid.NewGuid(), AwardedAmount = 900_000m, AwardCriterion = "LCRB", RecommendedAt = DateTime.UtcNow });
        r2Res.BiddingAwardRecommendationId = awardRecId;
        db.BACResolutions!.AddRange(nullRes, r2Res);
        await db.SaveChangesAsync();

        // H-4: GetAvailableAwardBacResolutions MUST NOT surface unlinked NULL-round resolution on a 2-round project
        var availRes = await new GetAvailableAwardBacResolutionsQueryHandler(uow)
            .Handle(new GetAvailableAwardBacResolutionsQuery(), CancellationToken.None);
        availRes.Data!.Select(x => x.Id).Should().Contain(r2Res.Id).And.NotContain(nullRes.Id);

        // M-1: Active Round 2 without Posted BiddingDocument -> ResolvePublicProjectTenantIdAsync returns null; with Posted doc -> returns tenantA
        var storageMock = new Mock<IFileStorageService>();
        var policy = new FileAccessPolicyService(db, new EnvelopeConfidentialityGuard(db));
        var registry = new FileRegistryService(db, storageMock.Object, policy, Options.Create(new FileRegistryOptions()), NullLogger<FileRegistryService>.Instance);
        (await registry.ResolvePublicProjectTenantIdAsync(projectId)).Should().BeNull("Round 2 has no Posted BiddingDocument yet");

        db.BiddingDocuments!.Add(new BiddingDocument { Id = Guid.NewGuid(), TenantId = tenantA, ProcurementProjectId = projectId, BiddingRoundId = r2Id, ProcurementCategoryId = Guid.NewGuid(), Status = "Posted" });
        await db.SaveChangesAsync();
        (await registry.ResolvePublicProjectTenantIdAsync(projectId)).Should().Be(tenantA);

        // M-2: CreateBiddingActivitySchedule accepts explicit BiddingRoundId on a 2-round project
        var createSchedRes = await new CreateBiddingActivityScheduleCommandHandler(uow).Handle(
            new CreateBiddingActivityScheduleCommand
            {
                ProjectId = projectId,
                BiddingRoundId = r2Id,
                ScheduleRequest = new CreateBiddingActivityScheduleRequest
                {
                    ProcurementActivityTypeId = actTypeId,
                    StartDate = DateTime.UtcNow.AddDays(1),
                    EndDate = DateTime.UtcNow.AddDays(5),
                    Venue = "BAC Hall"
                }
            }, CancellationToken.None);
        createSchedRes.Succeeded.Should().BeTrue();

        // M-3: GetProjectBidEvaluation populates AwardRecommendation.ResolutionNumber on a fresh DbContext
        using var freshDb = CreateDbWithTenant(dbName, tenantA);
        var freshUow = NoticeOfAwardTestHelpers.CreateUnitOfWork(freshDb);
        var evalDto = await new GetProjectBidEvaluationQueryHandler(freshUow)
            .Handle(new GetProjectBidEvaluationQuery(projectId, r2Id), CancellationToken.None);
        evalDto.Data!.AwardRecommendation!.ResolutionNumber.Should().Be("RES-R2-001");

        // Cross-tenant BiddingRoundId isolation (Tenant B cannot see Tenant A's round)
        using var tenantBDb = CreateDbWithTenant(dbName, tenantB);
        var tenantBUow = NoticeOfAwardTestHelpers.CreateUnitOfWork(tenantBDb);
        await FluentActions.Invoking(() =>
                new GetBiddingRoundByIdQueryHandler(tenantBUow).Handle(new GetBiddingRoundByIdQuery(projectId, r2Id), CancellationToken.None))
            .Should().ThrowAsync<NotFoundException>();
    }
}

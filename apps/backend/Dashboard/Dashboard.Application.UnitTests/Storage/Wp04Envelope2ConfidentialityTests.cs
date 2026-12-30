using System.Security.Claims;
using System.Text;
using ERPEZ.Api.Controllers;
using ERPEZ.Application.Features.Procurement.BidEvaluations.Queries.GetProjectBidEvaluation;
using ERPEZ.Application.Features.Procurement.BidEvaluations.Queries.GetProjectBiddingSubmissions;
using ERPEZ.Application.Features.Procurement.Projects.Queries.GetProjectSupplierApplications;
using ERPEZ.Application.Features.Procurement.SupplierPortal.Queries.GetBidNoticeDownloadUrl;
using ERPEZ.Application.Interfaces;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Application.Options;
using ERPEZ.Domain.Entities.Planning;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Entities.Storage;
using ERPEZ.Infrastructure.Persistence;
using ERPEZ.Infrastructure.Services;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Interfaces;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Sieve.Services;
using Xunit;

namespace Dashboard.Application.UnitTests.Storage;

/// <summary>
/// WP-0.4: Centralized RA 12009 Envelope 2 (Sealed Financial Bid) confidentiality enforcement.
/// Covers the 4-state Envelope1Result x Envelope2Opened truth table, cross-tenant denial,
/// MissingBlob/QuarantinedLegacy pre-storage denial, classification drift detection,
/// direct SAS denial, private/no-store preview & download streaming headers,
/// DTO masking across SupplierApplications / BiddingSubmissions / BidEvaluation,
/// structured audit events for allowed & denied attempts, and ordinary/GlobalTemplate regression checks.
/// </summary>
public class Wp04Envelope2ConfidentialityTests
{
    private readonly Guid tenantA = ApplicationDbContext.DefaultTestTenantId;
    private readonly Guid tenantB = Guid.NewGuid();

    private static ApplicationDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static UnitOfWork CreateUow(ApplicationDbContext db)
    {
        var sp = new Mock<IServiceProvider>();
        sp.Setup(s => s.GetService(typeof(ISieveProcessor))).Returns(Mock.Of<ISieveProcessor>());
        return new UnitOfWork(db, sp.Object);
    }

    private sealed class CapturingAuditSink : IFileAccessAuditSink
    {
        public List<FileAccessAuditEvent> Events { get; } = [];
        public void Record(FileAccessAuditEvent auditEvent) => Events.Add(auditEvent);
    }

    private async Task<(Guid ProjectId, Guid AppId, Guid Env1FileId, Guid Env2FileId, Guid SubmissionId)> SeedBidScenarioAsync(
        ApplicationDbContext db,
        string? envelope1Result,
        bool envelope2Opened,
        bool createOpeningRecord = true)
    {
        var projectId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var appId = Guid.NewGuid();
        var submissionId = Guid.NewGuid();
        var env1ChecklistId = Guid.NewGuid();
        var env2ChecklistId = Guid.NewGuid();
        var env1FileId = Guid.NewGuid();
        var env2FileId = Guid.NewGuid();

        db.ProcurementProjects!.Add(new ProcurementProject
        {
            Id = projectId,
            TenantId = tenantA,
            Title = "WP-0.4 Sealed Bidding Project",
            ABC = 1_000_000m,
            Status = "Published"
        });
        db.Suppliers!.Add(new Supplier
        {
            Id = supplierId,
            TenantId = tenantA,
            Name = "Sealed Bidder Corp",
            TINNumber = "111-222-333-000"
        });
        db.ProjectDocumentChecklists!.AddRange(
            new ProjectDocumentChecklist
            {
                Id = env1ChecklistId,
                TenantId = tenantA,
                ProcurementProjectId = projectId,
                CustomDocumentName = "Technical Eligibility",
                EnvelopeType = 1,
                IsRequired = true,
                OrderIndex = 1
            },
            new ProjectDocumentChecklist
            {
                Id = env2ChecklistId,
                TenantId = tenantA,
                ProcurementProjectId = projectId,
                CustomDocumentName = "Financial Bid Form",
                EnvelopeType = 2,
                IsRequired = true,
                OrderIndex = 2
            });

        var roundId = Guid.NewGuid();
        var scheduleId = Guid.NewGuid();

        db.BiddingRounds!.Add(new BiddingRound
        {
            Id = roundId,
            TenantId = tenantA,
            ProcurementProjectId = projectId,
            RoundNumber = 1,
            Status = ERPEZ.Domain.Enums.BiddingRoundStatus.Active,
            SnapshotABC = 1_000_000m
        });

        db.BiddingActivitySchedules!.Add(new BiddingActivitySchedule
        {
            Id = scheduleId,
            TenantId = tenantA,
            ProcurementProjectId = projectId,
            BiddingRoundId = roundId,
            ProcurementActivityTypeId = Guid.NewGuid(),
            StartDate = DateTime.UtcNow.AddDays(-1),
            EndDate = DateTime.UtcNow.AddDays(5),
            Status = "Pending"
        });

        var app = new PublicSupplierApplication
        {
            Id = appId,
            TenantId = tenantA,
            ProcurementProjectId = projectId,
            BiddingRoundId = roundId,
            CompanyName = "Sealed Bidder Corp",
            ContactPerson = "Juan",
            EmailAddress = "juan@bidder.test",
            ContactNumber = "09171234567",
            TinNumber = "111-222-333-000",
            BusinessAddress = "Manila",
            Status = "Submitted",
            SubmittedAt = DateTime.UtcNow,
            UploadedDocuments =
            [
                new ApplicationUploadedDocument
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantA,
                    ApplicationId = appId,
                    ChecklistItemId = env1ChecklistId,
                    BlobStorageUrl = $"/files/download/{env1FileId}",
                    OriginalFileName = "tech_eligibility.pdf",
                    UploadedAt = DateTime.UtcNow
                },
                new ApplicationUploadedDocument
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantA,
                    ApplicationId = appId,
                    ChecklistItemId = env2ChecklistId,
                    BlobStorageUrl = $"/files/download/{env2FileId}",
                    OriginalFileName = "financial_bid.pdf",
                    UploadedAt = DateTime.UtcNow
                }
            ]
        };
        db.PublicSupplierApplications!.Add(app);

        var submission = new BiddingSubmission
        {
            Id = submissionId,
            TenantId = tenantA,
            ProcurementProjectId = projectId,
            BiddingRoundId = roundId,
            SupplierId = supplierId,
            PublicSupplierApplicationId = appId,
            OriginalProposedAmount = 875_000m,
            BidSecurityType = "Bid Securing Declaration",
            SubmittedAt = DateTime.UtcNow
        };
        if (createOpeningRecord)
        {
            submission.BidOpeningRecord = new BidOpeningRecord
            {
                Id = Guid.NewGuid(),
                TenantId = tenantA,
                BiddingSubmissionId = submissionId,
                BiddingActivityScheduleId = scheduleId,
                Envelope1Result = envelope1Result ?? "Pending",
                Envelope2Opened = envelope2Opened,
                AsReadBidAmount = 875_000m,
                OpenedAt = DateTime.UtcNow
            };
        }
        db.BiddingSubmissions!.Add(submission);

        db.StoredFileMetadata!.AddRange(
            new StoredFileMetadata
            {
                Id = env1FileId,
                TenantId = tenantA,
                ContainerName = "permanent",
                BlobPath = $"{tenantA:N}/{env1FileId:N}/tech_eligibility.pdf",
                OriginalFileName = "tech_eligibility.pdf",
                ContentType = "application/pdf",
                LifecycleStatus = FileLifecycleStatus.Permanent,
                AccessScope = FileAccessScope.BidSubmissionEnvelope1,
                ConfidentialityLevel = FileConfidentialityLevel.Confidential,
                OwnerResourceType = "ApplicationUploadedDocument",
                OwnerResourceId = appId
            },
            new StoredFileMetadata
            {
                Id = env2FileId,
                TenantId = tenantA,
                ContainerName = "permanent",
                BlobPath = $"{tenantA:N}/{env2FileId:N}/financial_bid.pdf",
                OriginalFileName = "financial_bid.pdf",
                ContentType = "application/pdf",
                LifecycleStatus = FileLifecycleStatus.Permanent,
                AccessScope = FileAccessScope.BidSubmissionEnvelope2,
                ConfidentialityLevel = FileConfidentialityLevel.SealedFinancialBid,
                OwnerResourceType = "ApplicationUploadedDocument",
                OwnerResourceId = appId
            });

        await db.SaveChangesAsync();
        return (projectId, appId, env1FileId, env2FileId, submissionId);
    }

    private static FilesController CreateFilesController(
        IFileStorageService storage,
        IFileAccessPolicyService policy,
        Guid activeTenantId,
        string actorSub)
    {
        var tenantCtx = new Mock<ITenantContextService>();
        tenantCtx.SetupGet(t => t.TenantId).Returns(activeTenantId);
        var registryMock = new Mock<IFileRegistryService>();
        var privacyMock = new Mock<IStoragePrivacyGuard>();
        privacyMock.Setup(p => p.EnsureContainersPrivateAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var controller = new FilesController(
            storage,
            registryMock.Object,
            policy,
            tenantCtx.Object,
            Options.Create(new FileRegistryOptions { EnforceRegistry = true }),
            privacyMock.Object);

        var httpCtx = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, actorSub)],
                authenticationType: "TestAuth"))
        };
        controller.ControllerContext = new ControllerContext { HttpContext = httpCtx };
        return controller;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 1–4. Envelope1Result x Envelope2Opened Truth Table (Download, Preview, SAS, Audit)
    // ─────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("Pending", false, false)] // Env1 not Passed + Env2 not opened -> DENIED
    [InlineData("Failed", false, false)]  // Env1 Failed + Env2 not opened -> DENIED
    [InlineData("Passed", false, false)]  // Env1 Passed + Env2 not opened -> DENIED
    [InlineData("Pending", true, false)]  // Env1 not Passed + Env2 opened -> DENIED
    [InlineData("Failed", true, false)]   // Env1 Failed + Env2 opened -> DENIED
    [InlineData("Passed", true, true)]    // Env1 Passed + Env2 opened -> ALLOWED
    public async Task Envelope2TruthTable_DownloadAndPreview_ShouldEnforceBothConditionsAndAudit(
        string env1Result,
        bool env2Opened,
        bool expectedAllowed)
    {
        using var db = CreateDb();
        var (_, appId, _, env2FileId, _) = await SeedBidScenarioAsync(db, env1Result, env2Opened);
        var auditSink = new CapturingAuditSink();
        IFileAccessAuthorizer authorizer = new FileAccessPolicyService(db, new EnvelopeConfidentialityGuard(db), auditSink);

        var storageMock = new Mock<IFileStorageService>();
        storageMock.Setup(s => s.GetBlobByPathAsync("permanent", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(Encoding.UTF8.GetBytes("%PDF-1.4 financial bid")));

        var controller = CreateFilesController(storageMock.Object, authorizer, tenantA, "bac-chair-sub");

        var downloadResult = await controller.Download(env2FileId);
        var previewResult = await controller.Preview(env2FileId);

        if (expectedAllowed)
        {
            downloadResult.Should().BeOfType<FileStreamResult>();
            previewResult.Should().BeOfType<FileStreamResult>();
            controller.Response.Headers["Cache-Control"].ToString().Should().Be("private, no-store, no-cache");
            controller.Response.Headers["Pragma"].ToString().Should().Be("no-cache");
            controller.Response.Headers["X-Content-Type-Options"].ToString().Should().Be("nosniff");
            storageMock.Verify(s => s.GetBlobByPathAsync("permanent", It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        }
        else
        {
            downloadResult.Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(403);
            previewResult.Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(403);
            // Denied BEFORE any storage lookup
            storageMock.Verify(s => s.GetBlobByPathAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        // Direct SAS URL is ALWAYS denied (410) even when Envelope 2 is opened
        var sasResult = await controller.GetDownloadUrl(env2FileId);
        sasResult.Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(410);

        // Audit sink captured all 3 attempts with actor, tenant, file, resource, and timestamp
        auditSink.Events.Should().HaveCount(3);
        auditSink.Events[0].Operation.Should().Be(FileAccessOperation.Download);
        auditSink.Events[0].Allowed.Should().Be(expectedAllowed);
        auditSink.Events[0].ActorSub.Should().Be("bac-chair-sub");
        auditSink.Events[0].TenantId.Should().Be(tenantA);
        auditSink.Events[0].FileId.Should().Be(env2FileId);
        auditSink.Events[0].OwnerResourceId.Should().Be(appId);
        auditSink.Events[1].Operation.Should().Be(FileAccessOperation.Preview);
        auditSink.Events[1].Allowed.Should().Be(expectedAllowed);
        auditSink.Events[2].Operation.Should().Be(FileAccessOperation.GenerateDownloadUrl);
        auditSink.Events[2].Allowed.Should().BeFalse();
        auditSink.Events[2].HttpStatusCode.Should().Be(410);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 5. Cross-Tenant Denial, MissingBlob, QuarantinedLegacy, & Classification Drift
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task CrossTenant_EvenWhenEnvelope2Opened_ShouldDeny403BeforeStorageLookup()
    {
        using var db = CreateDb();
        var (_, _, _, env2FileId, _) = await SeedBidScenarioAsync(db, "Passed", envelope2Opened: true);
        var auditSink = new CapturingAuditSink();
        var authorizer = new FileAccessPolicyService(db, new EnvelopeConfidentialityGuard(db), auditSink);
        var storageMock = new Mock<IFileStorageService>();

        var controller = CreateFilesController(storageMock.Object, authorizer, tenantB, "attacker-sub");
        var res = await controller.Download(env2FileId);

        res.Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(403);
        storageMock.Verify(s => s.GetBlobByPathAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        auditSink.Events.Should().ContainSingle(e => !e.Allowed && e.HttpStatusCode == 403 && e.TenantId == tenantB);
    }

    [Fact]
    public async Task MissingBlob_And_QuarantinedLegacy_ShouldDenyBeforeStorageLookupAndAudit()
    {
        using var db = CreateDb();
        var missingId = Guid.NewGuid();
        var quarantinedId = Guid.NewGuid();
        db.StoredFileMetadata!.AddRange(
            new StoredFileMetadata
            {
                Id = missingId,
                TenantId = tenantA,
                ContainerName = "permanent",
                BlobPath = $"missing/{missingId:N}",
                OriginalFileName = "missing.pdf",
                LifecycleStatus = FileLifecycleStatus.MissingBlob
            },
            new StoredFileMetadata
            {
                Id = quarantinedId,
                TenantId = null,
                ContainerName = "permanent",
                BlobPath = $"orphan/{quarantinedId:N}.pdf",
                OriginalFileName = "orphan.pdf",
                LifecycleStatus = FileLifecycleStatus.QuarantinedLegacy
            });
        await db.SaveChangesAsync();

        var auditSink = new CapturingAuditSink();
        var authorizer = new FileAccessPolicyService(db, new EnvelopeConfidentialityGuard(db), auditSink);
        var storageMock = new Mock<IFileStorageService>();
        var controller = CreateFilesController(storageMock.Object, authorizer, tenantA, "user-1");

        (await controller.Download(missingId)).Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(404);
        (await controller.Preview(quarantinedId)).Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(403);

        storageMock.Verify(s => s.GetBlobByPathAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        auditSink.Events.Should().HaveCount(2);
        auditSink.Events.Should().OnlyContain(e => !e.Allowed);
    }

    [Fact]
    public async Task ClassificationDrift_ChecklistEnvelope2MarkedAsEnvelope1InRegistry_ShouldStillFailClosed()
    {
        using var db = CreateDb();
        var (_, _, _, env2FileId, _) = await SeedBidScenarioAsync(db, "Passed", envelope2Opened: false);

        // Simulate metadata classification drift (mislabeled as BidSubmissionEnvelope1/Confidential)
        var drifted = await db.StoredFileMetadata!.FirstAsync(f => f.Id == env2FileId);
        drifted.AccessScope = FileAccessScope.BidSubmissionEnvelope1;
        drifted.ConfidentialityLevel = FileConfidentialityLevel.Confidential;
        await db.SaveChangesAsync();

        var authorizer = new FileAccessPolicyService(db, new EnvelopeConfidentialityGuard(db));
        var decision = await authorizer.AuthorizeAsync(
            env2FileId,
            FileAccessOperation.Download,
            new FileAccessContext(tenantA, "bac-member", IsAuthenticated: true));

        decision.Allowed.Should().BeFalse();
        decision.HttpStatusCode.Should().Be(403);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 6. DTO Confidentiality Masking (SupplierApplications, BiddingSubmissions, BidEvaluation)
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task DtoQueries_ShouldMaskEnvelope2UrlsAndBidAmountsUntilOpened_AndRevealWhenOpened()
    {
        // Case A: Envelope 1 Passed, Envelope 2 NOT opened -> MUST MASK
        using (var db = CreateDb())
        {
            var (projectId, _, env1FileId, _, _) = await SeedBidScenarioAsync(db, "Passed", envelope2Opened: false);
            var guard = new EnvelopeConfidentialityGuard(db);
            var uow = CreateUow(db);

            var appsRes = await new GetProjectSupplierApplicationsQueryHandler(uow, guard)
                .Handle(new GetProjectSupplierApplicationsQuery(projectId), CancellationToken.None);
            appsRes.Succeeded.Should().BeTrue();
            var appDto = appsRes.Data!.Single();
            appDto.IsFinancialOpened.Should().BeFalse();
            appDto.TotalBidAmount.Should().BeNull();
            appDto.Documents.Single(d => d.EnvelopeType == 1).Url.Should().Contain(env1FileId.ToString());
            appDto.Documents.Single(d => d.EnvelopeType == 2).Url.Should().BeNull();

            var subsRes = await new GetProjectBiddingSubmissionsQueryHandler(uow, guard)
                .Handle(new GetProjectBiddingSubmissionsQuery(projectId), CancellationToken.None);
            var subDto = subsRes.Data!.Single();
            subDto.IsFinancialOpened.Should().BeFalse();
            subDto.OriginalProposedAmount.Should().BeNull();
            subDto.OpeningRecord!.AsReadBidAmount.Should().BeNull();
            subDto.Documents.Single(d => d.EnvelopeType == 2).Url.Should().BeNull();

            var evalRes = await new GetProjectBidEvaluationQueryHandler(uow, guard)
                .Handle(new GetProjectBidEvaluationQuery(projectId), CancellationToken.None);
            evalRes.Data!.EvaluatedBids.Should().BeEmpty();
        }

        // Case B: Envelope 1 Passed AND Envelope 2 Opened -> MUST REVEAL
        using (var db = CreateDb())
        {
            var (projectId, _, _, env2FileId, _) = await SeedBidScenarioAsync(db, "Passed", envelope2Opened: true);
            var guard = new EnvelopeConfidentialityGuard(db);
            var uow = CreateUow(db);

            var appsRes = await new GetProjectSupplierApplicationsQueryHandler(uow, guard)
                .Handle(new GetProjectSupplierApplicationsQuery(projectId), CancellationToken.None);
            var appDto = appsRes.Data!.Single();
            appDto.IsFinancialOpened.Should().BeTrue();
            appDto.TotalBidAmount.Should().Be(875_000m);
            appDto.Documents.Single(d => d.EnvelopeType == 2).Url.Should().Contain(env2FileId.ToString());

            var subsRes = await new GetProjectBiddingSubmissionsQueryHandler(uow, guard)
                .Handle(new GetProjectBiddingSubmissionsQuery(projectId), CancellationToken.None);
            var subDto = subsRes.Data!.Single();
            subDto.IsFinancialOpened.Should().BeTrue();
            subDto.OriginalProposedAmount.Should().Be(875_000m);
            subDto.OpeningRecord!.AsReadBidAmount.Should().Be(875_000m);
            subDto.Documents.Single(d => d.EnvelopeType == 2).Url.Should().Contain(env2FileId.ToString());

            var evalRes = await new GetProjectBidEvaluationQueryHandler(uow, guard)
                .Handle(new GetProjectBidEvaluationQuery(projectId), CancellationToken.None);
            evalRes.Data!.EvaluatedBids.Should().HaveCount(1);
            evalRes.Data.EvaluatedBids[0].OriginalProposedAmount.Should().Be(875_000m);
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 7. Regression Check: Ordinary Tenant Files & GlobalTemplate Files Remain Operational
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task OrdinaryTenantFile_And_GlobalTemplate_ShouldRemainOperational()
    {
        using var db = CreateDb();
        var ordinaryId = Guid.NewGuid();
        var globalTplId = Guid.NewGuid();
        db.StoredFileMetadata!.AddRange(
            new StoredFileMetadata
            {
                Id = ordinaryId,
                TenantId = tenantA,
                ContainerName = "permanent",
                BlobPath = $"{tenantA:N}/{ordinaryId:N}/memo.pdf",
                OriginalFileName = "memo.pdf",
                ContentType = "application/pdf",
                LifecycleStatus = FileLifecycleStatus.Permanent,
                AccessScope = FileAccessScope.TenantInternal,
                ConfidentialityLevel = FileConfidentialityLevel.Internal,
                OwnerResourceType = "MarketScoping",
                OwnerResourceId = Guid.NewGuid()
            },
            new StoredFileMetadata
            {
                Id = globalTplId,
                TenantId = null,
                ContainerName = "permanent",
                BlobPath = $"templates/{globalTplId:N}/oss.docx",
                OriginalFileName = "oss.docx",
                ContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                LifecycleStatus = FileLifecycleStatus.Permanent,
                AccessScope = FileAccessScope.GlobalTemplate,
                ConfidentialityLevel = FileConfidentialityLevel.Public,
                OwnerResourceType = "MasterDocumentType",
                OwnerResourceId = Guid.NewGuid()
            });
        await db.SaveChangesAsync();

        var auditSink = new CapturingAuditSink();
        var authorizer = new FileAccessPolicyService(db, new EnvelopeConfidentialityGuard(db), auditSink);
        var storageMock = new Mock<IFileStorageService>();
        storageMock.Setup(s => s.GetBlobByPathAsync("permanent", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(Encoding.UTF8.GetBytes("file-bytes")));

        var controller = CreateFilesController(storageMock.Object, authorizer, tenantA, "ordinary-user");
        (await controller.Download(ordinaryId)).Should().BeOfType<FileStreamResult>();
        (await controller.Preview(globalTplId)).Should().BeOfType<FileStreamResult>();

        auditSink.Events.Should().HaveCount(2);
        auditSink.Events.Should().OnlyContain(e => e.Allowed && e.HttpStatusCode == 200);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 8. WP-0.4b Targeted Polish Tests (M-1, M-2, M-3, Missing Records, Public Route)
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task EvaluatedBidsBranch_WhenSealed_ShouldMaskAmountsScoresAndEnvelope2Url_AndRevealWhenOpened()
    {
        using var db = CreateDb();
        var (projectId, _, env1FileId, env2FileId, submissionId) = await SeedBidScenarioAsync(db, "Passed", envelope2Opened: false);
        var submission = await db.BiddingSubmissions!.Include(s => s.BidOpeningRecord).FirstAsync(s => s.Id == submissionId);

        var evalId = Guid.NewGuid();
        db.BiddingEvaluations!.Add(new BiddingEvaluation
        {
            Id = evalId,
            TenantId = tenantA,
            ProcurementProjectId = projectId,
            BiddingRoundId = submission.BiddingRoundId,
            AwardCriterion = "MEARB",
            TechnicalWeight = 60m,
            FinancialWeight = 40m,
            Status = "Completed",
            EvaluatedBids =
            [
                new BiddingEvaluatedBid
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantA,
                    BiddingEvaluationId = evalId,
                    BidOpeningRecordId = submission.BidOpeningRecord!.Id,
                    SupplierId = submission.SupplierId,
                    EvaluatedBidPrice = 875_000m,
                    TechnicalScore = 88.0m,
                    NormalizedFinancialScore = 98.5m,
                    TotalScore = 92.2m,
                    Rank = 1,
                    Status = "Ranked",
                    IsResponsive = true
                }
            ]
        });
        await db.SaveChangesAsync();

        var guard = new EnvelopeConfidentialityGuard(db);
        var uow = CreateUow(db);

        // Sealed state: financial amounts, financial scores, and Envelope 2 URL MUST be null
        var sealedRes = await new GetProjectBidEvaluationQueryHandler(uow, guard)
            .Handle(new GetProjectBidEvaluationQuery(projectId), CancellationToken.None);
        var sealedBid = sealedRes.Data!.EvaluatedBids.Single();
        sealedBid.IsFinancialOpened.Should().BeFalse();
        sealedBid.OriginalProposedAmount.Should().BeNull();
        sealedBid.AsReadBidAmount.Should().BeNull();
        sealedBid.EvaluatedBidPrice.Should().BeNull();
        sealedBid.NormalizedFinancialScore.Should().BeNull();
        sealedBid.TotalScore.Should().BeNull();
        sealedBid.TechnicalScore.Should().Be(88.0m);
        sealedBid.Documents.Single(d => d.EnvelopeType == 1).Url.Should().Contain(env1FileId.ToString());
        sealedBid.Documents.Single(d => d.EnvelopeType == 2).Url.Should().BeNull();

        // Opened state: actual financial amounts, scores, and Envelope 2 URL MUST be returned
        submission.BidOpeningRecord.Envelope2Opened = true;
        await db.SaveChangesAsync();

        var openedRes = await new GetProjectBidEvaluationQueryHandler(uow, guard)
            .Handle(new GetProjectBidEvaluationQuery(projectId), CancellationToken.None);
        var openedBid = openedRes.Data!.EvaluatedBids.Single();
        openedBid.IsFinancialOpened.Should().BeTrue();
        openedBid.OriginalProposedAmount.Should().Be(875_000m);
        openedBid.AsReadBidAmount.Should().Be(875_000m);
        openedBid.EvaluatedBidPrice.Should().Be(875_000m);
        openedBid.NormalizedFinancialScore.Should().Be(98.5m);
        openedBid.TotalScore.Should().Be(92.2m);
        openedBid.Documents.Single(d => d.EnvelopeType == 2).Url.Should().Contain(env2FileId.ToString());
    }

    [Fact]
    public async Task MissingOpeningRecord_And_MissingBiddingSubmission_ShouldFailClosedAcrossPolicyAndDtos()
    {
        // A. Missing BidOpeningRecord
        using (var db = CreateDb())
        {
            var (projectId, _, _, env2FileId, _) = await SeedBidScenarioAsync(db, envelope1Result: null, envelope2Opened: false, createOpeningRecord: false);
            var guard = new EnvelopeConfidentialityGuard(db);
            var authorizer = new FileAccessPolicyService(db, guard);

            var decision = await authorizer.AuthorizeAsync(env2FileId, FileAccessOperation.Download, new FileAccessContext(tenantA, "user-1", IsAuthenticated: true));
            decision.Allowed.Should().BeFalse();
            decision.HttpStatusCode.Should().Be(403);

            var appsRes = await new GetProjectSupplierApplicationsQueryHandler(CreateUow(db), guard)
                .Handle(new GetProjectSupplierApplicationsQuery(projectId), CancellationToken.None);
            var appDto = appsRes.Data!.Single();
            appDto.IsFinancialOpened.Should().BeFalse();
            appDto.TotalBidAmount.Should().BeNull();
            appDto.Documents.Single(d => d.EnvelopeType == 2).Url.Should().BeNull();
        }

        // B. Missing BiddingSubmission completely
        using (var db = CreateDb())
        {
            var (projectId, _, _, env2FileId, submissionId) = await SeedBidScenarioAsync(db, envelope1Result: null, envelope2Opened: false, createOpeningRecord: false);
            var sub = await db.BiddingSubmissions!.FirstAsync(s => s.Id == submissionId);
            db.BiddingSubmissions!.Remove(sub);
            await db.SaveChangesAsync();

            var guard = new EnvelopeConfidentialityGuard(db);
            var authorizer = new FileAccessPolicyService(db, guard);

            var decision = await authorizer.AuthorizeAsync(env2FileId, FileAccessOperation.Preview, new FileAccessContext(tenantA, "user-1", IsAuthenticated: true));
            decision.Allowed.Should().BeFalse();
            decision.HttpStatusCode.Should().Be(403);

            var appsRes = await new GetProjectSupplierApplicationsQueryHandler(CreateUow(db), guard)
                .Handle(new GetProjectSupplierApplicationsQuery(projectId), CancellationToken.None);
            var appDto = appsRes.Data!.Single();
            appDto.IsFinancialOpened.Should().BeFalse();
            appDto.TotalBidAmount.Should().BeNull();
            appDto.Documents.Single(d => d.EnvelopeType == 2).Url.Should().BeNull();
        }
    }

    private sealed class ThrowingAuditSink : IFileAccessAuditSink
    {
        public void Record(FileAccessAuditEvent auditEvent) => throw new InvalidOperationException("Simulated audit sink outage");
    }

    [Fact]
    public async Task AuditSinkFailure_ShouldNotAlterAllowedOrDeniedDecisions_AndLogsOperationalError()
    {
        using var db = CreateDb();
        var (_, _, env1FileId, env2FileId, _) = await SeedBidScenarioAsync(db, "Passed", envelope2Opened: false);

        var loggerMock = new Mock<ILogger<FileAccessPolicyService>>();
        var authorizer = new FileAccessPolicyService(
            db,
            new EnvelopeConfidentialityGuard(db),
            new ThrowingAuditSink(),
            loggerMock.Object);

        var ctx = new FileAccessContext(tenantA, "bac-user", IsAuthenticated: true);

        // Allowed Envelope 1 file remains ALLOWED despite audit sink failure
        var allowedDecision = await authorizer.AuthorizeAsync(env1FileId, FileAccessOperation.Download, ctx);
        allowedDecision.Allowed.Should().BeTrue();
        allowedDecision.HttpStatusCode.Should().Be(200);

        // Denied sealed Envelope 2 file remains DENIED despite audit sink failure
        var deniedDecision = await authorizer.AuthorizeAsync(env2FileId, FileAccessOperation.Download, ctx);
        deniedDecision.Allowed.Should().BeFalse();
        deniedDecision.HttpStatusCode.Should().Be(403);

        // Operational error was logged for both failures
        loggerMock.Verify(
            l => l.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, _) => v.ToString()!.Contains("FILE_ACCESS_AUDIT_SINK_FAILURE")),
                It.IsAny<InvalidOperationException>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Exactly(2));
    }

    [Fact]
    public async Task PublicBidNoticeRoute_SuppliedWithSealedEnvelope2File_ShouldDenyBeforeStorageLookup()
    {
        using var db = CreateDb();
        var (projectId, _, _, env2FileId, _) = await SeedBidScenarioAsync(db, "Passed", envelope2Opened: true);
        var checklistItemId = Guid.NewGuid();

        var mediatorMock = new Mock<IMediator>();
        mediatorMock.Setup(m => m.Send(It.IsAny<GetBidNoticeDownloadUrlQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResponse<string>.Success($"/files/download/{env2FileId}"));

        var storageMock = new Mock<IFileStorageService>();
        var privacyMock = new Mock<IStoragePrivacyGuard>();
        privacyMock.Setup(p => p.EnsureContainersPrivateAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var authorizer = new FileAccessPolicyService(db, new EnvelopeConfidentialityGuard(db));
        var controller = new PublicProjectsController(mediatorMock.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var result = await controller.DownloadBidNotice(
            projectId,
            checklistItemId,
            storageMock.Object,
            authorizer,
            Options.Create(new FileRegistryOptions { EnforceRegistry = true }),
            privacyMock.Object);

        // Anonymous public route MUST reject a SealedFinancialBid file (401) and NEVER touch blob storage
        result.Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(401);
        storageMock.Verify(s => s.GetBlobByPathAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}

using System;
using System.Linq;
using System.Threading.Tasks;
using ERPEZ.Domain.Entities.Planning;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Enums;
using ERPEZ.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dashboard.Application.UnitTests.Features.Procurement.BidEvaluations;

/// <summary>
/// Test-only helper for legacy single-round unit tests: ensures each seeded ProcurementProject
/// has an Active Round 1 and links seeded single-round child entities to that round.
/// </summary>
internal static class BidEvaluationTestRoundHelper
{
    public static async Task EnsureActiveRound1AndLinkAsync(ApplicationDbContext context)
    {
        if (!await context.ProcurementActivityTypes!.AnyAsync(a => a.SystemRole == ProcurementActivitySystemRole.SubmissionOpeningOfBids && !a.IsDeleted))
        {
            context.ProcurementActivityTypes!.Add(new ProcurementActivityType
            {
                Id = Guid.NewGuid(),
                Name = "Submission & Opening of Bids",
                SystemRole = ProcurementActivitySystemRole.SubmissionOpeningOfBids,
                IsActive = true
            });
        }

        var projects = await context.ProcurementProjects!.IgnoreQueryFilters().ToListAsync();
        foreach (var project in projects)
        {
            var round = await context.BiddingRounds!.IgnoreQueryFilters()
                .FirstOrDefaultAsync(r => r.ProcurementProjectId == project.Id && !r.IsDeleted);

            if (round == null)
            {
                round = new BiddingRound
                {
                    Id = Guid.NewGuid(),
                    TenantId = project.TenantId,
                    ProcurementProjectId = project.Id,
                    RoundNumber = 1,
                    Status = BiddingRoundStatus.Active,
                    SnapshotABC = project.ABC,
                    SnapshotProcurementModeId = project.ProcurementModeId,
                    ActivatedAtUtc = DateTime.UtcNow,
                    ActivatedBy = "TestSeeder"
                };
                context.BiddingRounds!.Add(round);
            }

            foreach (var app in await context.PublicSupplierApplications!.IgnoreQueryFilters()
                .Where(a => a.ProcurementProjectId == project.Id && a.BiddingRoundId == null).ToListAsync())
            {
                app.TenantId = project.TenantId;
                app.BiddingRoundId = round.Id;
            }

            foreach (var sub in await context.BiddingSubmissions!.IgnoreQueryFilters()
                .Where(s => s.ProcurementProjectId == project.Id && s.BiddingRoundId == Guid.Empty).ToListAsync())
            {
                sub.BiddingRoundId = round.Id;
            }

            foreach (var eval in await context.BiddingEvaluations!.IgnoreQueryFilters()
                .Where(e => e.ProcurementProjectId == project.Id && e.BiddingRoundId == Guid.Empty).ToListAsync())
            {
                eval.BiddingRoundId = round.Id;
            }

            foreach (var rec in await context.BiddingAwardRecommendations!.IgnoreQueryFilters()
                .Where(a => a.ProcurementProjectId == project.Id && a.BiddingRoundId == Guid.Empty).ToListAsync())
            {
                rec.BiddingRoundId = round.Id;
            }

            foreach (var sched in await context.BiddingActivitySchedules!.IgnoreQueryFilters()
                .Where(s => s.ProcurementProjectId == project.Id && s.BiddingRoundId == null).ToListAsync())
            {
                sched.BiddingRoundId = round.Id;
            }

            // Ensure every BidOpeningRecord references a valid round-scoped BiddingActivitySchedule (H-3 fail-closed).
            var roundSchedule = await context.BiddingActivitySchedules!.IgnoreQueryFilters()
                .FirstOrDefaultAsync(s => s.ProcurementProjectId == project.Id && s.BiddingRoundId == round.Id && !s.IsDeleted);

            var projectSubmissionIds = await context.BiddingSubmissions!.IgnoreQueryFilters()
                .Where(s => s.ProcurementProjectId == project.Id)
                .Select(s => s.Id)
                .ToListAsync();

            var openings = await context.BidOpeningRecords!.IgnoreQueryFilters()
                .Where(o => projectSubmissionIds.Contains(o.BiddingSubmissionId))
                .ToListAsync();

            if (openings.Count > 0 && roundSchedule == null)
            {
                roundSchedule = new BiddingActivitySchedule
                {
                    Id = Guid.NewGuid(),
                    TenantId = project.TenantId,
                    ProcurementProjectId = project.Id,
                    BiddingRoundId = round.Id,
                    ProcurementActivityTypeId = Guid.NewGuid(),
                    StartDate = DateTime.UtcNow.AddDays(-1),
                    EndDate = DateTime.UtcNow.AddDays(5),
                    Status = "Completed"
                };
                context.BiddingActivitySchedules!.Add(roundSchedule);
            }

            if (roundSchedule != null)
            {
                foreach (var o in openings)
                {
                    var hasValidSchedule = o.BiddingActivityScheduleId != Guid.Empty &&
                        await context.BiddingActivitySchedules!.IgnoreQueryFilters()
                            .AnyAsync(s => s.Id == o.BiddingActivityScheduleId && s.BiddingRoundId == round.Id && !s.IsDeleted);
                    if (!hasValidSchedule)
                    {
                        o.BiddingActivityScheduleId = roundSchedule.Id;
                    }
                }
            }
        }

        await context.SaveChangesAsync();
    }
}

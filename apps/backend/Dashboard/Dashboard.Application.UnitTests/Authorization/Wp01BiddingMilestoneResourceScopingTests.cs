using ERPEZ.Application.Features.Procurement.BiddingSchedules.Commands.SetMilestoneCompletion;
using ERPEZ.Application.Features.Procurement.BiddingSchedules.Commands.UpdateBiddingMilestone;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Interfaces;
using FluentAssertions;
using Moq;
using Xunit;

namespace Dashboard.Application.UnitTests.Authorization;

/// <summary>
/// WP-0.1: a milestone may only be changed through the schedule (BAC Resolution) it belongs to.
/// </summary>
public class Wp01BiddingMilestoneResourceScopingTests
{
    private readonly Mock<IUnitOfWork> unitOfWorkMock = new();
    private readonly Mock<IBiddingActivityScheduleRepository> scheduleRepositoryMock = new();
    private readonly Guid milestoneId = Guid.NewGuid();
    private readonly Guid owningResolutionId = Guid.NewGuid();
    private readonly Guid otherResolutionId = Guid.NewGuid();

    public Wp01BiddingMilestoneResourceScopingTests()
    {
        unitOfWorkMock.Setup(u => u.BiddingActivityScheduleRepository).Returns(scheduleRepositoryMock.Object);
    }

    [Fact]
    public async Task UpdateMilestone_ThroughAnotherSchedule_ShouldFailWithoutWriting()
    {
        SetupMilestone("draft");
        var handler = new UpdateBiddingMilestoneCommandHandler(unitOfWorkMock.Object);

        var result = await handler.Handle(
            new UpdateBiddingMilestoneCommand(otherResolutionId, milestoneId, "2027-01-15", null, "test", "tester"),
            CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("does not belong to schedule");
        VerifyNoWrites();
    }

    [Fact]
    public async Task SetMilestoneCompletion_ThroughAnotherSchedule_ShouldFailWithoutWriting()
    {
        SetupMilestone("confirmed");
        var handler = new SetMilestoneCompletionCommandHandler(unitOfWorkMock.Object);

        var result = await handler.Handle(
            new SetMilestoneCompletionCommand(otherResolutionId, milestoneId, true, "tester"),
            CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("does not belong to schedule");
        VerifyNoWrites();
    }

    private void SetupMilestone(string scheduleStatus)
    {
        scheduleRepositoryMock
            .Setup(r => r.GetByIdAsync(milestoneId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BiddingActivitySchedule
            {
                Id = milestoneId,
                BACResolutionId = owningResolutionId,
                ScheduleStatus = scheduleStatus
            });
    }

    private void VerifyNoWrites()
    {
        scheduleRepositoryMock.Verify(r => r.Update(It.IsAny<BiddingActivitySchedule>()), Times.Never);
        unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }
}

using WeChatOllamaAutoReply;
using Xunit;

namespace WeChatOllamaAutoReply.Tests;

public sealed class PilotNavigationStateTests
{
    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    public void Navigation_RespectsUserActivityDraftsAndTheOffSwitch(bool idle, bool draft, bool enabled)
    {
        Assert.False(new PilotNavigationState().BeginListRepair(10, DateTimeOffset.Now, idle, draft, enabled));
    }

    [Fact]
    public void HiddenContact_RestoresTheListOnceAndDoesNotKeepScrollingAStableList()
    {
        var state = new PilotNavigationState();
        var now = DateTimeOffset.Now;
        Assert.True(state.BeginListRepair(10, now, true, false, true));
        state.SettleList(20);
        Assert.False(state.BeginListRepair(20, now.AddSeconds(5), true, false, true));
        // User scrolls away again, or a new message changes the list.
        Assert.True(state.BeginListRepair(30, now.AddSeconds(6), true, false, true));
    }

    [Fact]
    public void ACancelledScroll_RetriesAfterTheCooldown()
    {
        var state = new PilotNavigationState();
        var now = DateTimeOffset.Now;
        Assert.True(state.BeginListRepair(10, now, true, false, true));
        Assert.False(state.BeginListRepair(10, now.AddMilliseconds(300), true, false, true));
        Assert.True(state.BeginListRepair(10, now.AddSeconds(2), true, false, true));
    }

    [Fact]
    public void PauseAndResume_CanRestoreTheSameListAgain()
    {
        var state = new PilotNavigationState();
        state.SettleList(10);
        state.Reset();
        Assert.True(state.BeginListRepair(10, DateTimeOffset.Now, true, false, true));
    }

    [Fact]
    public void APartialScroll_ContinuesUntilTheListActuallyStopsMoving()
    {
        var state = new PilotNavigationState();
        var now = DateTimeOffset.Now;
        Assert.True(state.BeginListRepair(10, now, true, false, true));
        state.ObserveScroll(10, 20);
        Assert.True(state.BeginListRepair(20, now.AddSeconds(2), true, false, true));
        state.ObserveScroll(20, 30);
        Assert.True(state.BeginListRepair(30, now.AddSeconds(4), true, false, true));
        state.ObserveScroll(30, 30);
        Assert.False(state.BeginListRepair(30, now.AddSeconds(6), true, false, true));
    }

    [Fact]
    public void FullSweepStaysStoppedUntilAnUnreadChange()
    {
        var state = new PilotNavigationState();
        var now = DateTimeOffset.Now;
        state.ObserveSearchSignal(10, null, false);
        Assert.Equal(120, state.SweepStep(now, true));
        state.ObserveSweep(4, 1);
        Assert.Equal(120, state.SweepStep(now.AddSeconds(1), true));
        state.ObserveSweep(1, 1);
        Assert.Equal(-1, state.SweepStep(now.AddSeconds(2), true));
        state.ObserveSweep(1, 2);
        Assert.Equal(0, state.SweepStep(now.AddSeconds(3), false));
        Assert.Equal(-1, state.SweepStep(now.AddSeconds(4), true));
        state.ObserveSweep(2, 2);
        Assert.Equal(120, state.SweepStep(now.AddSeconds(5), true));
        state.ObserveSweep(2, 1);
        Assert.Equal(120, state.SweepStep(now.AddSeconds(6), true));
        state.ObserveSweep(1, 1);
        state.ObserveSearchSignal(10, null, false);
        Assert.Equal(0, state.SweepStep(now.AddHours(2), true));
        state.ObserveSearchSignal(11, null, false);
        Assert.Equal(120, state.SweepStep(now.AddHours(2), true));
    }

    [Fact]
    public void HiddenContactOnlyStartsOneSearchAndContinuousMotionIsBounded()
    {
        var state = new PilotNavigationState();
        var now = DateTimeOffset.Now;
        state.ObserveSearchSignal(0, null, false);
        Assert.Equal(0, state.SweepStep(now, true));
        for (var step = 0; step < 14; step++)
        {
            state.ObserveSearchSignal(0, "客户", false);
            Assert.Equal(120, state.SweepStep(now.AddSeconds(step), true));
            state.ObserveSweep(1, 2);
        }
        Assert.Equal(0, state.SweepStep(now.AddSeconds(15), true));
        state.ObserveSearchSignal(0, "客户", false);
        Assert.Equal(0, state.SweepStep(now.AddHours(1), true));
    }

    [Fact]
    public void VisiblePendingMessageStopsTheSweep()
    {
        var state = new PilotNavigationState();
        var now = DateTimeOffset.Now;
        state.ObserveSearchSignal(10, null, false);
        Assert.Equal(120, state.SweepStep(now, true));
        state.ObserveSearchSignal(10, null, true);
        Assert.Equal(0, state.SweepStep(now.AddSeconds(2), true));
    }

    [Fact]
    public void FindingAHiddenSelectedChatOnTheWayUpStopsTheSearch()
    {
        var state = new PilotNavigationState();
        var now = DateTimeOffset.Now;
        state.ObserveSearchSignal(0, "客户", false);
        Assert.Equal(120, state.SweepStep(now, true));
        state.ObserveSweep(2, 1);
        state.ObserveSearchSignal(0, null, false, visibleContact: "客户");
        Assert.Equal(0, state.SweepStep(now.AddSeconds(1), true));
    }

    [Fact]
    public void FindingUnreadDownTheListDoesNotDiscardTheReturnTrip()
    {
        var state = new PilotNavigationState();
        var now = DateTimeOffset.Now;
        state.ObserveSearchSignal(1, null, false);
        Assert.Equal(120, state.SweepStep(now, true));
        state.ObserveSweep(1, 1);
        var down = state.SweepStep(now.AddSeconds(1), true);
        Assert.Equal(-1, down);
        state.RecordSweepScroll(down);
        // The next capture can be lost if WeChat loses focus during the scroll.
        state.ObserveSearchSignal(1, null, true);
        Assert.Equal(120, state.SweepStep(now.AddSeconds(2), true));
        state.ObserveSweep(2, 1);
        Assert.Equal(120, state.SweepStep(now.AddSeconds(3), true));
        state.ObserveSweep(1, 1);
        Assert.Equal(0, state.SweepStep(now.AddSeconds(4), true));
    }

    [Fact]
    public void ExhaustingDownwardScanStillLeavesAnIndependentReturnBudget()
    {
        var state = new PilotNavigationState();
        var now = DateTimeOffset.Now;
        state.ObserveSearchSignal(1, null, false);
        Assert.Equal(120, state.SweepStep(now, true));
        state.ObserveSweep(1, 1);
        for (var page = 0; page < 14; page++)
        {
            var step = state.SweepStep(now.AddSeconds(page + 1), true);
            Assert.Equal(-1, step);
            state.RecordSweepScroll(step);
            state.ObserveSweep(1, 2);
        }
        Assert.Equal(120, state.SweepStep(now.AddSeconds(16), true));
        state.ObserveSweep(2, 1);
        Assert.Equal(120, state.SweepStep(now.AddSeconds(17), true));
        state.ObserveSweep(1, 1);
        Assert.Equal(0, state.SweepStep(now.AddSeconds(18), true));
    }

    [Fact]
    public void OpeningUnreadContact_DoesNotLoseItWhenBadgeOrNavigationTimeoutExpires()
    {
        var state = new PilotDeliveryState();
        state.RememberPending("店主");
        Assert.True(state.BeginAttempt("店主", 10, false, DateTimeOffset.Now.AddSeconds(10)));
    }
}

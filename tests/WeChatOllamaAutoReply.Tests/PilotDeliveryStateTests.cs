using System.Drawing;
using WeChatOllamaAutoReply;
using Xunit;

namespace WeChatOllamaAutoReply.Tests;

public sealed class PilotDeliveryStateTests
{
    [Fact]
    public void TransientFailures_RetryTheSameMessageUntilDeliveryIsConfirmed()
    {
        var state = new PilotDeliveryState();
        var now = DateTimeOffset.Now;
        state.Complete("店主", 10);
        Assert.True(state.BeginAttempt("店主", 11, false, now));
        // Focus, draft verification and model failures never call Complete.
        Assert.False(state.BeginAttempt("店主", 11, false, now.AddMilliseconds(300)));
        Assert.True(state.BeginAttempt("店主", 11, false, now.AddSeconds(2)));
        Assert.True(state.BeginAttempt("店主", 11, false, now.AddSeconds(4)));
        state.Complete("店主", 12); // Confirmed outgoing frame.
        Assert.False(state.BeginAttempt("店主", 12, false, now.AddSeconds(6)));
    }

    [Fact]
    public void ContactSwitchesAndIdentityFailures_DoNotDiscardPendingMessages()
    {
        var state = new PilotDeliveryState();
        var now = DateTimeOffset.Now;
        state.Complete("店主", 10);
        Assert.False(state.BeginAttempt("其他人", 500, false, now));
        Assert.True(state.BeginAttempt("店主", 11, false, now.AddSeconds(5)));
        Assert.False(state.BeginAttempt("其他人", 500, false, now.AddSeconds(6)));
        Assert.True(state.BeginAttempt("店主", 11, false, now.AddSeconds(7)));
    }

    [Fact]
    public void AFirstUnreadMessage_IsRetriedEvenAfterItsBadgeDisappears()
    {
        var state = new PilotDeliveryState();
        var now = DateTimeOffset.Now;
        Assert.True(state.BeginAttempt("店主", 11, true, now));
        Assert.True(state.BeginAttempt("店主", 11, false, now.AddSeconds(2)));
    }

    [Fact]
    public void NewerMessages_DoNotWaitForThePreviousRetryDelay()
    {
        var state = new PilotDeliveryState();
        var now = DateTimeOffset.Now;
        state.Complete("店主", 10);
        Assert.True(state.BeginAttempt("店主", 11, false, now));
        Assert.True(state.BeginAttempt("店主", 12, false, now.AddMilliseconds(300)));
    }

    [Fact]
    public void ResumingKeepsTheLastHandledFrameAndProcessesAChangedFrame()
    {
        var state = new PilotDeliveryState();
        var now = DateTimeOffset.Now;
        Assert.False(state.BeginAttempt("店主", 10, false, now));
        Assert.False(state.BeginAttempt("店主", 10, false, now.AddSeconds(2)));
        Assert.True(state.BeginAttempt("店主", 11, false, now.AddSeconds(3)));
        state.Complete("店主", 12);
        Assert.False(state.BeginAttempt("店主", 12, false, now.AddSeconds(4)));
        Assert.False(state.BeginAttempt("第一次打开", 15, false, now.AddSeconds(4)));
    }

    [Fact]
    public void DotConversationTitleIsRecognizedBesideItsTimestamp()
    {
        using var image = new Bitmap(960, 991);
        image.SetPixel(149, 128, Color.White);
        image.SetPixel(150, 128, Color.White);
        image.SetPixel(207, 124, Color.White);
        Assert.True(VisualWeChatClient.PilotIsDotRowLabel(image, 100));
        image.SetPixel(153, 115, Color.White);
        Assert.False(VisualWeChatClient.PilotIsDotRowLabel(image, 100));
    }

    [Fact]
    public void SendPoint_UsesAVisibleGreenPartOfTheButtonOnly()
    {
        using var image = new Bitmap(960, 991);
        var bounds = new Rectangle(200, 100, 960, 991);
        var green = Color.FromArgb(0, 180, 100);
        image.SetPixel(878, 936, green);
        image.SetPixel(924, 936, green);
        image.SetPixel(878, 958, green);

        Assert.Equal(new Point(1124, 1036), VisualWeChatClient.PilotVisibleSendPoint(image, bounds,
            point => point == new Point(1124, 1036) || point == new Point(1078, 1058)));
        Assert.Null(VisualWeChatClient.PilotVisibleSendPoint(image, bounds, point => point == new Point(1124, 1058)));
        image.SetPixel(878, 936, Color.Black);
        Assert.Null(VisualWeChatClient.PilotVisibleSendPoint(image, bounds, _ => true));
    }

    [Fact]
    public void FirstSelectedRow_CanBeRecognizedWhenItsLeftEdgeIsCovered()
    {
        using var image = new Bitmap(960, 991);
        image.SetPixel(80, 137, Color.Black);
        image.SetPixel(246, 137, Color.FromArgb(0, 180, 100));
        image.SetPixel(264, 137, Color.FromArgb(0, 180, 100));
        Assert.True(VisualWeChatClient.PilotSelected(image, 100));
        image.SetPixel(264, 137, Color.Black);
        Assert.False(VisualWeChatClient.PilotSelected(image, 100));
    }

    [Fact]
    public void HeaderMatching_AllowsOnlySmallPositionJitterAndKeepsExactContent()
    {
        using var header = new Bitmap(135, 31);
        using (var paint = Graphics.FromImage(header))
        {
            paint.Clear(Color.FromArgb(31, 31, 31));
            paint.FillRectangle(Brushes.White, 8, 8, 12, 12);
        }
        using var image = new Bitmap(960, 991);
        using (var paint = Graphics.FromImage(image)) paint.DrawImageUnscaled(header, 293, 53);
        Assert.Equal(0, VisualWeChatClient.PilotHeaderError(image, header));
        using (var paint = Graphics.FromImage(image)) paint.FillRectangle(Brushes.Black, 292, 52, 135, 31);
        Assert.True(VisualWeChatClient.PilotHeaderError(image, header) > 1);
    }

    [Fact]
    public void AvatarMatching_ToleratesTheLeftOverlayButRejectsADifferentVisibleHalf()
    {
        using var avatar = new Bitmap(25, 25);
        using var image = new Bitmap(50, 50);
        using (var paint = Graphics.FromImage(avatar)) paint.Clear(Color.LightGray);
        using (var paint = Graphics.FromImage(image)) paint.DrawImageUnscaled(avatar, 10, 10);
        using (var paint = Graphics.FromImage(image)) paint.FillRectangle(Brushes.Black, 10, 10, 12, 25);
        Assert.Equal(0, VisualWeChatClient.PilotAvatarError(image, 10, 10, avatar));
        using (var paint = Graphics.FromImage(image)) paint.FillRectangle(Brushes.DarkRed, 22, 10, 13, 25);
        Assert.True(VisualWeChatClient.PilotAvatarError(image, 10, 10, avatar) > 5);
    }
}

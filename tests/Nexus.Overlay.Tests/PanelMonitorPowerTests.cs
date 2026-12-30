using Xunit;

namespace Nexus.Overlay.Tests;

public sealed class PanelMonitorPowerTests
{
    private const string Kiosk = "http://127.0.0.1:9400/panel?surface=y70";
    private const string Page = "http://127.0.0.1:9400/panel/Y70_record-1?displayHz=60";

    [Fact]
    public void CorrectsAnImmediateUnpromptedWakeOnceOnly()
    {
        var power = new PanelMonitorPower(Kiosk);
        var request = new PanelMonitorPower.Pending(Page, 1, 0, 10);
        power.WatchWake(request, 400);
        Assert.False(power.ObserveDisplay(1, 425, 10));
        Assert.False(power.ObserveDisplay(0, 450, 10));
        Assert.True(power.ObserveDisplay(1, 500, 10));
        Assert.False(power.ObserveDisplay(1, 600, 10));
        Assert.Null(power.TakeDue(899));
        var retry = power.TakeDue(900)!.Value;
        Assert.True(retry.CanPost(900, 10));
        power.WatchWake(retry, 900);
        Assert.False(power.ObserveDisplay(0, 910, 10));
        Assert.False(power.ObserveDisplay(1, 920, 10));
        Assert.Null(power.TakeDue(1500));
    }

    [Theory]
    [InlineData(501, 11u)]
    [InlineData(1600, 10u)]
    [InlineData(501, null)]
    public void NeverCorrectsAnInputWakeOrLateWake(long now, uint? tick)
    {
        var power = new PanelMonitorPower(Kiosk);
        power.WatchWake(new PanelMonitorPower.Pending(Page, 1, 0, 10), 400);
        power.ObserveDisplay(0, 450, 10);
        Assert.False(power.ObserveDisplay(1, now, tick));
        Assert.Null(power.TakeDue(3000));
    }

    [Fact]
    public void WaitsForReleaseAndRetiresCancelledOrExpiredRequests()
    {
        var power = new PanelMonitorPower(Kiosk);
        Assert.True(power.TryArm(Page, 1, 0, 10));
        Assert.False(power.TryArm(Page, 2, 10, 10));
        Assert.Null(power.TakeDue(399));
        Assert.False(power.Cancel(Page, 2));
        Assert.True(power.Cancel(Page, 1));
        Assert.Null(power.TakeDue(500));
        Assert.True(power.TryArm(Page, 3, 1000, 11));
        Assert.False(power.TakeDue(1500)!.Value.CanPost(1500, 12));
        Assert.True(power.TryArm(Page, 4, 2000, 13));
        Assert.False(power.TakeDue(3100)!.Value.CanPost(3100, 13));
        Assert.True(power.TryArm(Page, 5, 4000, 14));
        Assert.True(power.TakeDue(4500)!.Value.CanPost(4500, 14));
        Assert.Null(power.TakeDue(4501));
    }

    [Fact]
    public void LiveKioskPostsOnlyDisplayOffAndAcknowledgesTheRequest()
    {
        var power = new PanelMonitorPower(Kiosk);
        var message = PanelHostMessage.Parse("""{"type":"nexus.panel.monitorsOff","requestId":17}""", 550, 1920);
        Assert.Equal(PanelMessageKind.MonitorsOff, message.Kind);
        Assert.Equal(17, message.RequestId);
        var sent = new List<(uint, IntPtr, IntPtr)>();
        bool Post(uint msg, IntPtr command, IntPtr value)
        {
            sent.Add((msg, command, value));
            return true;
        }

        Assert.True(power.TryPost(Page, 0, Post));
        Assert.False(power.TryPost(Page, 10, Post));
        Assert.Equal((0x0112u, (IntPtr)0xF170, (IntPtr)2), Assert.Single(sent));
        Assert.True(power.TryPost(Page, 2000, Post));
        Assert.Equal("""{"type":"nexus.panel.monitorsOffResult","requestId":17,"accepted":true}""",
            PanelMonitorPower.Result(message.RequestId, true));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("https://127.0.0.1:9400/panel/abc")]
    [InlineData("http://127.0.0.1:9401/panel/abc")]
    [InlineData("http://127.0.0.1:9400/devices")]
    [InlineData("http://127.0.0.1:9400/panel?simulator=1")]
    [InlineData("http://127.0.0.1:9400/panel/abc?simulator=1")]
    [InlineData("http://127.0.0.1:9400/panel/phone")]
    [InlineData("http://127.0.0.1:9400/panel/abc/other")]
    public void RejectsOtherDocuments(string? source)
    {
        var power = new PanelMonitorPower(Kiosk);
        Assert.False(power.TryPost(source, 0, (_, _, _) => throw new InvalidOperationException()));
    }

    [Theory]
    [InlineData("""{"type":"nexus.panel.monitorsOff"}""")]
    [InlineData("""{"type":"nexus.panel.monitorsOff","requestId":0}""")]
    [InlineData("""{"type":"nexus.panel.monitorsOff","requestId":-1}""")]
    [InlineData("""{"type":"nexus.panel.monitorsOff","requestId":"17"}""")]
    [InlineData("""{"type":"nexus.panel.monitorsOff","requestId":1.5}""")]
    [InlineData("""{"type":"nexus.panel.monitorsOff","requestId":1,"command":"sleep"}""")]
    [InlineData("""{"type":"nexus.panel.monitorsOff","requestId":1,"requestId":2}""")]
    public void RejectsInvalidRequests(string json)
        => Assert.Equal(PanelMessageKind.Ignored, PanelHostMessage.Parse(json, 550, 1920).Kind);

    [Fact]
    public void ReportsFailedDispatchWithoutRetry()
    {
        var power = new PanelMonitorPower(Kiosk);
        Assert.False(power.TryPost(Page, 0, (_, _, _) => false));
        Assert.Equal("""{"type":"nexus.panel.monitorsOffResult","requestId":17,"accepted":false}""",
            PanelMonitorPower.Result(17, false));
    }
}

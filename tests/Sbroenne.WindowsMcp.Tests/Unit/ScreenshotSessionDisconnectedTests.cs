using Sbroenne.WindowsMcp.Automation;
using Sbroenne.WindowsMcp.Capture;
using Sbroenne.WindowsMcp.Models;

namespace Sbroenne.WindowsMcp.Tests.Unit;

/// <summary>
/// Unit tests for the screenshot answer in a disconnected Windows session.
/// </summary>
public sealed class ScreenshotSessionDisconnectedTests
{
    private sealed class FakeSessionConnectionDetector(bool disconnected) : SessionConnectionDetector
    {
        public override bool IsSessionDisconnected() => disconnected;
    }

    /// <summary>
    /// Reports a secure desktop, like a disconnected session does when only that check runs.
    /// </summary>
    private sealed class AlwaysSecureDesktopDetector : SecureDesktopDetector
    {
        public override bool IsSecureDesktopActive() => true;
    }

    [Theory]
    [InlineData(CaptureTarget.PrimaryScreen)]
    [InlineData(CaptureTarget.Region)]
    public async Task Capture_InDisconnectedSession_ReportsSessionDisconnected(CaptureTarget target)
    {
        // Arrange
        var service = new ScreenshotService(
            new MonitorService(),
            new AlwaysSecureDesktopDetector(),
            new ImageProcessor(),
            new FakeSessionConnectionDetector(disconnected: true));
        var request = new ScreenshotControlRequest
        {
            Action = ScreenshotAction.Capture,
            Target = target,
            Region = target == CaptureTarget.Region ? new CaptureRegion(0, 0, 8, 8) : null
        };

        // Act
        var result = await service.ExecuteAsync(request);

        // Assert
        Assert.False(result.Success);
        Assert.Equal("session_disconnected", result.ErrorCode);
        Assert.Contains("disconnected", result.Message);
    }

    [Fact]
    public async Task Capture_InConnectedSessionWithSecureDesktop_StillReportsSecureDesktopActive()
    {
        // Arrange
        var service = new ScreenshotService(
            new MonitorService(),
            new AlwaysSecureDesktopDetector(),
            new ImageProcessor(),
            new FakeSessionConnectionDetector(disconnected: false));
        var request = new ScreenshotControlRequest
        {
            Action = ScreenshotAction.Capture,
            Target = CaptureTarget.PrimaryScreen
        };

        // Act
        var result = await service.ExecuteAsync(request);

        // Assert
        Assert.False(result.Success);
        Assert.Equal("secure_desktop_active", result.ErrorCode);
    }

    [Theory]
    [InlineData(4, true)] // WTSDisconnected
    [InlineData(0, false)] // WTSActive
    [InlineData(1, false)] // WTSConnected
    [InlineData(5, false)] // WTSIdle
    public void IsDisconnectedState_OnlyMatchesWtsDisconnected(int connectState, bool expected)
    {
        Assert.Equal(expected, SessionConnectionDetector.IsDisconnectedState(connectState));
    }

    [Fact]
    public void IsSessionDisconnected_InThisSession_DoesNotThrow()
    {
        // The test host runs in an interactive or service session; only the call is checked.
        _ = new SessionConnectionDetector().IsSessionDisconnected();
    }
}

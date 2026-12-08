using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using Sbroenne.WindowsMcp.Automation;
using Sbroenne.WindowsMcp.Capture;
using Sbroenne.WindowsMcp.Input;
using Sbroenne.WindowsMcp.Models;
using Sbroenne.WindowsMcp.Tools;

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
    private sealed class FakeSecureDesktopDetector(bool active = true) : SecureDesktopDetector
    {
        public override bool IsSecureDesktopActive() => active;
    }

    [Theory]
    [InlineData(CaptureTarget.PrimaryScreen)]
    [InlineData(CaptureTarget.Region)]
    public async Task Capture_InDisconnectedSession_ReportsSessionDisconnected(CaptureTarget target)
    {
        // Arrange
        var service = new ScreenshotService(
            new MonitorService(),
            new FakeSecureDesktopDetector(),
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
            new FakeSecureDesktopDetector(),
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
    [InlineData(null)]
    [InlineData("not-a-window-handle")]
    public async Task AnnotatedCapture_InDisconnectedSession_ReportsDisconnectBeforeWindowDiscovery(string? windowHandle)
    {
        using var thread = new UIAutomationThread();
        var service = CreateAnnotatedService(thread, disconnected: true);

        var result = await service.CaptureAsync(windowHandle);

        Assert.False(result.Success);
        Assert.Equal("session_disconnected", result.ErrorCode);
        Assert.Contains("Reconnect to the session", result.ErrorMessage);
    }

    [Theory]
    [InlineData(true, true, null, "session_disconnected")]
    [InlineData(false, true, null, "secure_desktop_active")]
    [InlineData(false, false, "not-a-window-handle", "capture_error")]
    public async Task AnnotatedToolCapture_PreservesErrorCode(
        bool disconnected, bool secureDesktop, string? windowHandle, string expectedErrorCode)
    {
        using var thread = new UIAutomationThread();
        var service = CreateAnnotatedService(thread, disconnected, secureDesktop);

        var result = await ScreenshotControlTool.CaptureAnnotatedAsync(
            service, windowHandle, imageFormat: null, quality: 60, outputMode: null,
            outputPath: null, includeImage: false, CancellationToken.None);

        Assert.True(result.IsError);
        Assert.Empty(result.Content.OfType<ImageContentBlock>());
        using var json = JsonDocument.Parse(Assert.Single(result.Content.OfType<TextContentBlock>()).Text);
        Assert.False(json.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal(expectedErrorCode, json.RootElement.GetProperty("errorCode").GetString());
        if (disconnected)
        {
            Assert.Contains("Reconnect to the session", json.RootElement.GetProperty("message").GetString());
        }
    }

    private static AnnotatedScreenshotService CreateAnnotatedService(
        UIAutomationThread thread, bool disconnected, bool secureDesktop = true)
    {
        var monitors = new MonitorService();
        var images = new ImageProcessor();
        var automation = new UIAutomationService(
            thread, monitors, new MouseInputService(), new KeyboardInputService(),
            windowActivator: null, new ElevationDetector(), NullLogger<UIAutomationService>.Instance);
        var screenshots = new ScreenshotService(
            monitors, new FakeSecureDesktopDetector(secureDesktop), images,
            new FakeSessionConnectionDetector(disconnected));
        return new AnnotatedScreenshotService(automation, screenshots, images);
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

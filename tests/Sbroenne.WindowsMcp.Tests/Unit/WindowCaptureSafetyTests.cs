using Sbroenne.WindowsMcp.Automation;
using Sbroenne.WindowsMcp.Capture;
using Sbroenne.WindowsMcp.Models;

namespace Sbroenne.WindowsMcp.Tests.Unit;

public sealed class WindowCaptureSafetyTests
{
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public void UnsupportedDpiAwareness_ReturnsErrorWithoutCapturingScreenPixels(int awareness)
    {
        var service = new ScreenshotService(new MonitorService(), new SecureDesktopDetector(), new ImageProcessor());

        var result = service.CaptureWindowUsingPrintWindow(
            IntPtr.Zero, 1, 1, new ScreenshotControlRequest(), default, awareness);

        Assert.False(result.Success);
        Assert.Equal("capture_error", result.ErrorCode);
        Assert.Null(result.ImageData);
        Assert.Contains("DPI", result.Message, StringComparison.Ordinal);
        Assert.Contains("region", result.Message, StringComparison.Ordinal);
    }
}

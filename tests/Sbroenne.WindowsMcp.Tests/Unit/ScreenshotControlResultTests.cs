using System.Text.Json;
using System.Text.Json.Serialization;
using Sbroenne.WindowsMcp.Capture;
using Sbroenne.WindowsMcp.Models;

namespace Sbroenne.WindowsMcp.Tests.Unit;

public sealed class ScreenshotControlResultTests
{
    [Fact]
    public void SuccessfulResults_IncludeNullErrorCode()
    {
        var image = new ProcessedImage([1], 1, 1, 1, 1, "png");
        var metadata = new CompositeScreenshotMetadata
        {
            CaptureTime = DateTimeOffset.UnixEpoch,
            VirtualScreen = new VirtualScreenBounds { X = 0, Y = 0, Width = 1, Height = 1 },
            Monitors = [],
            ImageWidth = 1,
            ImageHeight = 1
        };
        ScreenshotControlResult[] results =
        [
            ScreenshotControlResult.CaptureSuccess(image, "Captured"),
            ScreenshotControlResult.CaptureSuccess("AQ==", 1, 1, "png"),
            ScreenshotControlResult.CompositeSuccess(image, metadata, "Captured"),
            ScreenshotControlResult.CompositeSuccess("AQ==", metadata, "Captured"),
            ScreenshotControlResult.MonitorListSuccess([], new VirtualScreenInfo(0, 0, 1, 1), "Found"),
            ScreenshotControlResult.AnnotatedSuccess("AQ==", 1, 1, "png", [])
        ];
        var options = new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

        foreach (var result in results)
        {
            Assert.True(result.Success);
            Assert.Null(result.ErrorCode);
            using var json = JsonDocument.Parse(JsonSerializer.Serialize(result, options));
            Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("errorCode").ValueKind);
        }
    }
}

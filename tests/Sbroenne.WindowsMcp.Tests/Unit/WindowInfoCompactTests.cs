using System.Text.Json;
using Sbroenne.WindowsMcp.Models;

namespace Sbroenne.WindowsMcp.Tests.Unit;

public sealed class WindowInfoCompactTests
{
    [Theory]
    [InlineData("FormProbeCadaster", "FormProbeCadaster")]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("1772538", null)]
    [InlineData(" 1772538 ", null)]
    public void WindowResponses_IncludeOnlyMeaningfulAutomationIds(string? automationId, string? expected)
    {
        var full = new WindowInfo
        {
            Handle = "123",
            Title = "Probe",
            AutomationId = automationId,
            ClassName = "WindowsForms10.Window",
            ProcessName = "Probe",
            ProcessId = 42,
            Bounds = new WindowBounds { X = 0, Y = 0, Width = 100, Height = 100 },
            State = WindowState.Normal,
            MonitorIndex = 0
        };

        foreach (var list in new[] { false, true })
        {
            var result = list
                ? WindowManagementResult.CreateListSuccess(new[] { full })
                : WindowManagementResult.CreateWindowSuccess(full);
            var json = JsonSerializer.SerializeToElement(result);
            var window = list ? json.GetProperty("windows")[0] : json.GetProperty("window");

            Assert.Equal("123", window.GetProperty("handle").GetString());
            if (expected is null)
            {
                Assert.False(window.TryGetProperty("automationId", out _));
            }
            else
            {
                Assert.Equal(expected, window.GetProperty("automationId").GetString());
            }
        }
    }
}

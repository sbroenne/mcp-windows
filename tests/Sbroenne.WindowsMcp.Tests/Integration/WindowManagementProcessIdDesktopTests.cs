using Sbroenne.WindowsMcp.Models;
using Sbroenne.WindowsMcp.Tests.Integration.TestHarness;
using Sbroenne.WindowsMcp.Tools;
using PidTests = Sbroenne.WindowsMcp.Tests.Tools.WindowManagementProcessIdTests;

namespace Sbroenne.WindowsMcp.Tests.Integration;

[Collection("UITestHarness")]
[Trait("Category", "RequiresDesktop")]
public sealed class WindowManagementProcessIdDesktopTests(UITestHarnessFixture fixture)
{
    [Fact]
    public async Task List_WithProcessId_ReturnsOnlyWindowsOfThatProcess()
    {
        var result = await PidTests.ListAsync(processId: Environment.ProcessId);
        Assert.False(result.IsError, PidTests.Text(result));

        var windows = PidTests.Windows(result);
        Assert.Contains(windows, w => w.GetProperty("handle").GetString() == fixture.TestWindowHandleString);
        Assert.All(windows, w => Assert.Equal(Environment.ProcessId, w.GetProperty("pid").GetInt32()));
    }

    [Fact]
    public async Task List_ReturnsPidStateAndBounds()
    {
        var result = await PidTests.ListAsync(processId: Environment.ProcessId);
        Assert.False(result.IsError, PidTests.Text(result));

        var window = Assert.Single(PidTests.Windows(result),
            w => w.GetProperty("handle").GetString() == fixture.TestWindowHandleString);
        Assert.Equal(Environment.ProcessId, window.GetProperty("pid").GetInt32());
        Assert.False(string.IsNullOrEmpty(window.GetProperty("state").GetString()));
        Assert.Equal(4, window.GetProperty("bounds").GetArrayLength());
    }

    [Fact]
    public async Task Find_WithProcessIdOnly_ReturnsWindowsOfThatProcess()
    {
        var result = await WindowManagementTool.ExecuteAsync(
            action: WindowAction.Find,
            handle: null,
            title: null,
            processName: null,
            processId: Environment.ProcessId,
            filter: null,
            regex: false,
            includeAllDesktops: false,
            x: null,
            y: null,
            width: null,
            height: null,
            timeoutMs: null,
            target: null,
            monitorIndex: null,
            state: null,
            excludeTitle: null,
            discardChanges: false,
            cancellationToken: CancellationToken.None);

        Assert.False(result.IsError, PidTests.Text(result));
        var windows = PidTests.Windows(result);
        Assert.Contains(windows, w => w.GetProperty("handle").GetString() == fixture.TestWindowHandleString);
        Assert.All(windows, w => Assert.Equal(Environment.ProcessId, w.GetProperty("pid").GetInt32()));
    }
}

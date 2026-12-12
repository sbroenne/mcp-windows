using System.Text.Json;
using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using Sbroenne.WindowsMcp.Automation;
using Sbroenne.WindowsMcp.Capture;
using Sbroenne.WindowsMcp.Cli;
using Sbroenne.WindowsMcp.Models;
using Sbroenne.WindowsMcp.Tests.Integration.TestHarness;
using Sbroenne.WindowsMcp.Tools;
using Sbroenne.WindowsMcp.Window;

namespace Sbroenne.WindowsMcp.Tests.Integration;

[Collection("UITestHarness")]
[Trait("Category", "RequiresDesktop")]
public sealed class WindowAutomationIdTests(UITestHarnessFixture fixture)
{
    [Fact]
    public async Task WaitFor_ReturnsFoundWindowWhenIdReadExceedsDeadline()
    {
        var title = (string)Assert.IsType<UITestHarnessForm>(fixture.Form).Invoke(() => fixture.Form!.Text);
        using var thread = new UIAutomationThread();
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocked = thread.ExecuteAsync(() => { started.SetResult(); release.Wait(); });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            var monitor = new MonitorService();
            var elevation = new ElevationDetector();
            var activator = new WindowActivator();
            using var automation = new UIAutomationService(
                thread, monitor, new(), new(), activator, elevation, NullLogger<UIAutomationService>.Instance);
            var service = new WindowService(new(elevation), activator, monitor, new(), automation);
            var clock = Stopwatch.StartNew();

            var result = await service.WaitForWindowAsync(title, timeoutMs: 1000).WaitAsync(TimeSpan.FromSeconds(3));

            Assert.True(result.Success, result.Error);
            Assert.Equal(fixture.TestWindowHandleString, result.Window!.Handle);
            Assert.Null(result.Window.AutomationId);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3));
        }
        finally
        {
            release.Set();
            await blocked;
        }
    }

    [Fact]
    public async Task FindAndSnapshot_IncludeControlAndRootAutomationIds()
    {
        var form = Assert.IsType<UITestHarnessForm>(fixture.Form);
        var originalName = (string)form.Invoke(() => form.Name);
        try
        {
            form.Invoke(() => form.Name = "FormProbeCadaster");
            var service = WindowsToolsBase.UIAutomationService;
            var found = await service.FindElementsAsync(new ElementQuery
            {
                WindowHandle = fixture.TestWindowHandleString,
                AutomationId = "UsernameInput",
                RequireUnique = true
            });
            Assert.True(found.Success, found.ErrorMessage);
            Assert.Equal("UsernameInput", Assert.Single(found.Items!).AutomationId);

            var snapshot = await service.GetTreeAsync(fixture.TestWindowHandleString, null, 5, null);
            Assert.True(snapshot.Success, snapshot.ErrorMessage);
            Assert.Equal("FormProbeCadaster", Assert.Single(snapshot.Tree!).AutomationId);
        }
        finally
        {
            form.Invoke(() => form.Name = originalName);
        }
    }

    [Theory]
    [InlineData(false, "list")]
    [InlineData(false, "find")]
    [InlineData(false, "wait_for")]
    [InlineData(true, "list")]
    [InlineData(true, "find")]
    [InlineData(true, "wait_for")]
    public async Task Discovery_ReturnsMeaningfulRootIdAndOmitsNumericIds(bool cli, string action)
    {
        var form = Assert.IsType<UITestHarnessForm>(fixture.Form);
        var originalName = (string)form.Invoke(() => form.Name);
        var title = (string)form.Invoke(() => form.Text);
        try
        {
            foreach (var name in new[] { "FormProbeCadaster", "1772538", "" })
            {
                form.Invoke(() => form.Name = name);
                using var result = await InvokeAsync(cli, action, title);
                var root = result.RootElement;
                Assert.True(root.GetProperty("success").GetBoolean(), root.ToString());
                if (action != "wait_for")
                {
                    Assert.Equal(root.GetProperty("windows").GetArrayLength(), root.GetProperty("count").GetInt32());
                }
                var window = action == "wait_for"
                    ? root.GetProperty("window")
                    : Assert.Single(root.GetProperty("windows").EnumerateArray(),
                        window => window.GetProperty("handle").GetString() == fixture.TestWindowHandleString);
                if (name == "FormProbeCadaster")
                {
                    Assert.Equal(name, window.GetProperty("automationId").GetString());
                }
                else
                {
                    Assert.False(window.TryGetProperty("automationId", out _));
                }
            }
        }
        finally
        {
            form.Invoke(() => form.Name = originalName);
        }
    }

    private static async Task<JsonDocument> InvokeAsync(bool cli, string action, string title)
    {
        if (cli)
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            var args = ParsedArgs.Parse(["window", action, action == "list" ? "--filter" : "--title", title]);
            var code = await CommandDispatcher.DispatchAsync(args, output, error, CancellationToken.None);
            Assert.Equal(0, code);
            return JsonDocument.Parse(output.ToString());
        }

        var result = await WindowManagementTool.ExecuteAsync(
            action: Enum.Parse<WindowAction>(action == "wait_for" ? "WaitFor" : action, ignoreCase: true),
            handle: null, title: title, processName: null, processId: null, filter: title, regex: false,
            includeAllDesktops: false, x: null, y: null, width: null, height: null,
            timeoutMs: 2000, target: null, monitorIndex: null, state: null,
            excludeTitle: null, discardChanges: false, cancellationToken: CancellationToken.None);
        Assert.False(result.IsError);
        return JsonDocument.Parse(Assert.Single(result.Content.OfType<TextContentBlock>()).Text);
    }
}

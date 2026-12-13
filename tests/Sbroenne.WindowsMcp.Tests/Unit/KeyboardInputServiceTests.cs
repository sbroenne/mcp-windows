using Sbroenne.WindowsMcp.Input;
using Sbroenne.WindowsMcp.Models;
using Sbroenne.WindowsMcp.Automation;
using Sbroenne.WindowsMcp.Tools;
using ModelContextProtocol.Protocol;

namespace Sbroenne.WindowsMcp.Tests.Unit;

public sealed class KeyboardInputServiceTests
{
    [Theory]
    [InlineData(UIA3ControlTypeIds.Edit, "RichEditD2DPT", true)]
    [InlineData(UIA3ControlTypeIds.Document, "RichEditD2DPT", true)]
    [InlineData(UIA3ControlTypeIds.Document, "richeditd2dpt", true)]
    [InlineData(UIA3ControlTypeIds.DataItem, "RichEditD2DPT", false)]
    [InlineData(UIA3ControlTypeIds.Button, "RichEditD2DPT", false)]
    [InlineData(UIA3ControlTypeIds.Edit, "EXCEL6", false)]
    [InlineData(UIA3ControlTypeIds.Document, "Chrome_RenderWidgetHostHWND", false)]
    public void TextObservation_RequiresAKnownLiveEditor(int controlType, string className, bool expected)
    {
        Assert.Equal(expected, KeyboardTextObserver.IsTextEditor(controlType, className));
    }

    [Theory]
    [InlineData("ab", "acb", null, "", "c", true)]
    [InlineData("a", "aa", null, "", "a", true)]
    [InlineData("abc", "axc", "b", "", "x", true)]
    [InlineData("abc", "ac", "ab", "", "a", true)]
    [InlineData("abab", "abx", "ab", "", "x", true)]
    [InlineData("a", "a", "a", "", "a", true)]
    [InlineData("a", "a", "", "", "a", false)]
    [InlineData("a", "a\r", "", "", "\n", true)]
    [InlineData("Old content\r", "P\r", "Old content\r", "", "P", false)]
    [InlineData("Old content\r", "P", "Old content\r", "", "P", true)]
    [InlineData("a", "ab", "", "", "c", false)]
    [InlineData("a", "abc", "", "", "b", false)]
    [InlineData("abc", "axc", "", "", "x", false)]
    [InlineData("abc", "ax", "", "", "x", false)]
    [InlineData("", "\ud83d\ude80", "", "", "\ud83d\ude80", true)]
    [InlineData("", "\ud83d", "", "", "\ud83d\ude80", false)]
    public void TextAcknowledgement_RequiresTheExpectedInsertion(
        string before, string after, string? selectionBefore, string? selectionAfter, string inserted, bool expected)
    {
        Assert.Equal(expected, KeyboardTextObserver.HasConsumed(
            new(before, selectionBefore, true), new(after, selectionAfter, true), inserted));
    }
    [Theory]
    [InlineData(0, 30000, 30000)]
    [InlineData(1000, 30000, 130000)]
    [InlineData(int.MaxValue, 30000, int.MaxValue)]
    public void TextTimeout_IncludesPacingWithoutOverflow(int length, int timeout, int expected)
    {
        Assert.Equal(expected, KeyboardInputService.GetTextTimeoutMs(length, timeout));
    }

    [Fact]
    public async Task TypeTextAsync_WithCancelledToken_ThrowsBeforeSendingInput()
    {
        using var service = new KeyboardInputService();
        using var cancellationSource = new CancellationTokenSource();
        cancellationSource.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.TypeTextAsync("must-not-be-typed", new nint(-1), cancellationSource.Token));
    }

    [Fact]
    public async Task TypeTextAsync_WithCancelledToken_DoesNotInjectInput()
    {
        using var service = new KeyboardInputService();
        using var cancellationSource = new CancellationTokenSource();
        cancellationSource.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.TypeTextAsync("must-not-be-typed", cancellationSource.Token));
    }

    [Fact]
    public async Task KeyDownAsync_WithWrongForegroundWindow_ReturnsGuardFailure()
    {
        using var service = new KeyboardInputService();

        var result = await service.KeyDownAsync(
            "a",
            new nint(-1),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(KeyboardControlErrorCode.WrongTargetWindow, result.ErrorCode);
    }

    [Fact]
    public async Task KeyUpAsync_WithWrongForegroundWindow_StillReleasesHeldKey()
    {
        var sends = 0;
        using var service = new KeyboardInputService((count, _) =>
        {
            sends++;
            return count;
        });

        var keyDown = await service.KeyDownAsync("a");
        var keyUp = await service.KeyUpAsync("a", new nint(-1));

        Assert.True(keyDown.Success);
        Assert.True(keyUp.Success);
        Assert.Equal(2, sends);
        Assert.Empty(service.GetHeldKeyNames());
    }

    [Fact]
    public async Task KeyUpAsync_WhenSendInputFails_KeepsKeyTracked()
    {
        var sends = 0;
        using var service = new KeyboardInputService((count, _) =>
        {
            sends++;
            return sends == 2 ? 0 : count;
        });

        Assert.True((await service.KeyDownAsync("a")).Success);

        var failedRelease = await service.KeyUpAsync("a");

        Assert.False(failedRelease.Success);
        Assert.Equal("a", Assert.Single(failedRelease.HeldKeys!));
        Assert.Equal("a", Assert.Single(service.GetHeldKeyNames()));
        Assert.True((await service.KeyUpAsync("a")).Success);
    }

    [Fact]
    public async Task ReleaseAllKeysAsync_WhenSomeKeyUpsFail_KeepsOnlyUnreleasedKeysTracked()
    {
        var sends = 0;
        using var service = new KeyboardInputService((count, _) =>
        {
            sends++;
            return sends == 4 ? 0 : count;
        });

        Assert.True((await service.KeyDownAsync("a")).Success);
        Assert.True((await service.KeyDownAsync("b")).Success);

        var result = await service.ReleaseAllKeysAsync();

        Assert.False(result.Success);
        Assert.Single(service.GetHeldKeyNames());
        Assert.Equal(4, sends);
        Assert.True((await service.KeyUpAsync(service.GetHeldKeyNames()[0])).Success);
    }

    [Fact]
    public async Task Dispose_ReleasesHeldKeys()
    {
        var sends = 0;
        var service = new KeyboardInputService((count, _) =>
        {
            sends++;
            return count;
        });

        Assert.True((await service.KeyDownAsync("a")).Success);

        service.Dispose();

        Assert.Equal(2, sends);
        Assert.Empty(service.GetHeldKeyNames());
    }

    [Fact]
    public async Task ProcessExit_ReleasesHeldKeys()
    {
        var sends = 0;
        using var service = new KeyboardInputService((count, _) =>
        {
            sends++;
            return count;
        });

        Assert.True((await service.KeyDownAsync("a")).Success);

        service.OnProcessExit(null, EventArgs.Empty);

        Assert.Equal(2, sends);
        Assert.Empty(service.GetHeldKeyNames());
    }

    [Fact]
    public async Task HostedCleanup_ReleasesHeldKeysAtShutdown()
    {
        var sends = 0;
        using var service = new KeyboardInputService((count, _) =>
        {
            sends++;
            return count;
        });
        var cleanup = new KeyboardInputCleanupHostedService(() => service);

        Assert.True((await service.KeyDownAsync("a")).Success);

        await cleanup.StopAsync(CancellationToken.None);

        Assert.Equal(2, sends);
        Assert.Empty(service.GetHeldKeyNames());
    }

    [Fact]
    public async Task HostedCleanup_WhenReleaseFails_ReportsFailureAndKeepsKeyTracked()
    {
        var sends = 0;
        using var service = new KeyboardInputService((count, _) =>
        {
            sends++;
            return sends == 2 ? 0 : count;
        });
        var cleanup = new KeyboardInputCleanupHostedService(() => service);

        Assert.True((await service.KeyDownAsync("a")).Success);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => cleanup.StopAsync(CancellationToken.None));

        Assert.Equal("a", Assert.Single(service.GetHeldKeyNames()));
        Assert.True((await service.KeyUpAsync("a")).Success);
    }

    [Theory]
    [InlineData(KeyboardAction.KeyUp)]
    [InlineData(KeyboardAction.ReleaseAll)]
    public async Task ReleaseActions_DoNotParseOrActivateWindowHandle(KeyboardAction action)
    {
        var result = await KeyboardControlTool.ExecuteAsync(
            "not-a-window",
            action,
            text: null,
            key: action == KeyboardAction.KeyUp ? "not-held" : null,
            modifiers: null,
            repeat: 1,
            sequence: null,
            interKeyDelayMs: null,
            clearFirst: false,
            CancellationToken.None);
        var payload = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

        if (action == KeyboardAction.KeyUp)
        {
            Assert.True(result.IsError);
            Assert.Contains("KeyNotHeld", payload);
        }
        else
        {
            Assert.False(result.IsError);
        }
    }

    [Fact]
    public async Task ReleaseAll_StillRequiresWindowHandle()
    {
        var result = await KeyboardControlTool.ExecuteAsync(
            "",
            KeyboardAction.ReleaseAll,
            text: null,
            key: null,
            modifiers: null,
            repeat: 1,
            sequence: null,
            interKeyDelayMs: null,
            clearFirst: false,
            CancellationToken.None);
        var payload = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

        Assert.True(result.IsError);
        Assert.Contains("windowHandle is required", payload);
    }

    [Fact]
    public async Task ExecuteSequenceAsync_WithWrongForegroundWindow_ReturnsGuardFailure()
    {
        using var service = new KeyboardInputService();

        var result = await service.ExecuteSequenceAsync(
            [new KeySequenceItem { Key = "a" }],
            interKeyDelayMs: 0,
            expectedForegroundWindow: new nint(-1),
            cancellationToken: CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(KeyboardControlErrorCode.WrongTargetWindow, result.ErrorCode);
    }

    [Fact]
    public async Task TypeTextAsync_WithWrongForegroundWindow_ReturnsGuardFailure()
    {
        using var service = new KeyboardInputService();

        var result = await service.TypeTextAsync(
            "must-not-be-typed",
            new nint(-1),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(KeyboardControlErrorCode.WrongTargetWindow, result.ErrorCode);
        Assert.Equal(0, result.CharactersTyped ?? 0);
    }

    [Fact]
    public async Task PressKeyAsync_WithWrongForegroundWindow_ReturnsGuardFailure()
    {
        using var service = new KeyboardInputService();

        var result = await service.PressKeyAsync(
            "A",
            ModifierKey.Ctrl,
            repeat: 1,
            new nint(-1),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(KeyboardControlErrorCode.WrongTargetWindow, result.ErrorCode);
    }

    [Fact]
    public async Task WaitForIdleAsync_WithCancelledToken_ThrowsOperationCanceled()
    {
        using var cancellationSource = new CancellationTokenSource();
        cancellationSource.Cancel();
        var service = new KeyboardInputService();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.WaitForIdleAsync(cancellationSource.Token));
    }
}

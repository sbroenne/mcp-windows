using System.Runtime.Versioning;
using Sbroenne.WindowsMcp.Automation;
using Sbroenne.WindowsMcp.Capture;
using Sbroenne.WindowsMcp.Native;
using Sbroenne.WindowsMcp.Utilities;

namespace Sbroenne.WindowsMcp.Window;

/// <summary>
/// Main window management service that orchestrates window operations.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowService
{
    private readonly WindowEnumerator _enumerator;
    private readonly WindowActivator _activator;
    private readonly MonitorService _monitorService;
    private readonly SecureDesktopDetector _secureDesktopDetector;
    private readonly UIAutomationService? _automationService;

    /// <summary>
    /// Default timeout for wait_for action in milliseconds.
    /// </summary>
    private const int DefaultWaitForTimeoutMs = 30000;

    /// <summary>
    /// Timeout for waiting for save dialogs to appear after WM_CLOSE. Set generously so the tool
    /// tolerates apps that are slow to raise their "Save changes?" prompt under system load; the
    /// wait exits early as soon as the dialog is found or the parent window closes on its own.
    /// </summary>
    private static readonly TimeSpan SaveDialogTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Polling interval for dialog detection retry loop.
    /// </summary>
    private static readonly TimeSpan SaveDialogPollInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// Timeout for waiting for window to close after WM_CLOSE (and after any save dialog is
    /// dismissed). Generous enough to absorb teardown latency under load; the wait returns as soon
    /// as the window is gone, so a successful close is still reported promptly.
    /// </summary>
    private static readonly TimeSpan WindowCloseTimeout = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Polling interval for checking if window has closed.
    /// </summary>
    private const int WindowClosePollIntervalMs = 50;

    /// <summary>
    /// Initializes a new instance of the <see cref="WindowService"/> class.
    /// </summary>
    /// <param name="enumerator">Window enumerator service.</param>
    /// <param name="activator">Window activator service.</param>
    /// <param name="monitorService">Monitor service for multi-monitor support.</param>
    /// <param name="secureDesktopDetector">Secure desktop detector.</param>
    /// <param name="automationService">UI automation service for dialog dismissal and root window IDs.</param>
    public WindowService(
        WindowEnumerator enumerator,
        WindowActivator activator,
        MonitorService monitorService,
        SecureDesktopDetector secureDesktopDetector,
        UIAutomationService? automationService = null)
    {
        ArgumentNullException.ThrowIfNull(enumerator);
        ArgumentNullException.ThrowIfNull(activator);
        ArgumentNullException.ThrowIfNull(monitorService);
        ArgumentNullException.ThrowIfNull(secureDesktopDetector);

        _enumerator = enumerator;
        _activator = activator;
        _monitorService = monitorService;
        _secureDesktopDetector = secureDesktopDetector;
        _automationService = automationService;
    }

    /// <inheritdoc/>
    public Task<WindowManagementResult> ListWindowsAsync(
        string? filter = null,
        bool useRegex = false,
        bool includeAllDesktops = false,
        int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return ListWindowsCoreAsync(filter, useRegex, includeAllDesktops, processId, includeUntitled: false, cancellationToken);
    }

    internal Task<WindowManagementResult> ListLaunchWindowsAsync(CancellationToken cancellationToken) =>
        ListWindowsCoreAsync(null, false, true, null, includeUntitled: true, cancellationToken);

    private async Task<WindowManagementResult> ListWindowsCoreAsync(
        string? filter,
        bool useRegex,
        bool includeAllDesktops,
        int? processId,
        bool includeUntitled,
        CancellationToken cancellationToken)
    {
        try
        {
            var windows = includeUntitled
                ? await _enumerator.EnumerateLaunchWindowsAsync(cancellationToken)
                : await _enumerator.EnumerateWindowsAsync(filter, useRegex, includeAllDesktops, processId, cancellationToken);
            if (!includeUntitled)
            {
                windows = await AddAutomationIdsAsync(windows, cancellationToken);
            }
            return WindowManagementResult.CreateListSuccess(windows);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.EnumerationFailed,
                $"Failed to enumerate windows: {ex.Message}");
        }
    }

    /// <inheritdoc/>
    public async Task<WindowManagementResult> FindWindowAsync(
        string? title,
        string? processName = null,
        bool useRegex = false,
        int? processId = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var windows = await _enumerator.FindWindowsAsync(title, processName, useRegex, processId, cancellationToken);
            windows = await AddAutomationIdsAsync(windows, cancellationToken);
            return WindowManagementResult.CreateListSuccess(windows);
        }
        catch (System.Text.RegularExpressions.RegexParseException ex)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.InvalidRegexPattern,
                $"Invalid regex pattern: {ex.Message}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.EnumerationFailed,
                $"Failed to find windows: {ex.Message}");
        }
    }

    private async Task<IReadOnlyList<WindowInfo>> AddAutomationIdsAsync(
        IReadOnlyList<WindowInfo> windows, CancellationToken cancellationToken)
    {
        var result = new List<WindowInfo>(windows.Count);
        foreach (var window in windows)
        {
            result.Add(await AddAutomationIdAsync(window, cancellationToken));
        }
        return result;
    }

    private async Task<WindowInfo> AddAutomationIdAsync(
        WindowInfo window, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_automationService is null)
        {
            return window;
        }

        var automationId = await _automationService.GetWindowAutomationIdAsync(
            nint.Parse(window.Handle, System.Globalization.CultureInfo.InvariantCulture), cancellationToken, timeout);
        return window with { AutomationId = automationId };
    }

    /// <inheritdoc/>
    public async Task<WindowManagementResult> ActivateWindowAsync(
        nint handle,
        CancellationToken cancellationToken = default)
    {
        if (handle == IntPtr.Zero)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.InvalidHandle,
                "Invalid window handle (zero)");
        }

        // Check for secure desktop
        if (_secureDesktopDetector.IsSecureDesktopActive())
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.SecureDesktopActive,
                "Cannot activate window while secure desktop (UAC prompt or lock screen) is active");
        }

        // Get current window info
        var windowInfo = await _enumerator.GetWindowInfoAsync(handle, cancellationToken);
        if (windowInfo is null)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.WindowNotFound,
                $"Window with handle {handle} not found");
        }

        // NOTE: We intentionally do NOT check windowInfo.IsElevated here.
        // The elevation detection can have false positives in CI environments.
        // If the window IS actually elevated, the activation attempt will fail
        // with a clear error from Windows APIs (UIPI block).

        // Attempt activation
        bool success = await _activator.ActivateWindowAsync(handle, useFallbackStrategies: true, cancellationToken);

        if (!success)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.ActivationFailed,
                "Failed to activate window after trying all strategies");
        }

        // Get updated window info
        var updatedInfo = await _enumerator.GetWindowInfoAsync(handle, cancellationToken);
        return WindowManagementResult.CreateWindowSuccess(updatedInfo ?? windowInfo);
    }

    /// <inheritdoc/>
    public async Task<WindowManagementResult> GetForegroundWindowAsync(
        CancellationToken cancellationToken = default)
    {
        // Check for secure desktop
        if (_secureDesktopDetector.IsSecureDesktopActive())
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.SecureDesktopActive,
                "Secure desktop (UAC prompt or lock screen) is active");
        }

        var foregroundHandle = _activator.GetForegroundWindow();
        if (foregroundHandle == IntPtr.Zero)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.WindowNotFound,
                "No foreground window found");
        }

        var windowInfo = await _enumerator.GetWindowInfoAsync(foregroundHandle, cancellationToken);
        if (windowInfo is null)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.WindowNotFound,
                "Foreground window info not available");
        }
        return WindowManagementResult.CreateWindowSuccess(windowInfo);
    }

    /// <inheritdoc/>
    public async Task<WindowManagementResult> MinimizeWindowAsync(
        nint handle,
        CancellationToken cancellationToken = default)
    {
        return await ChangeWindowStateAsync(handle, WindowAction.Minimize, NativeConstants.SW_MINIMIZE, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<WindowManagementResult> MaximizeWindowAsync(
        nint handle,
        CancellationToken cancellationToken = default)
    {
        return await ChangeWindowStateAsync(handle, WindowAction.Maximize, NativeConstants.SW_MAXIMIZE, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<WindowManagementResult> RestoreWindowAsync(
        nint handle,
        CancellationToken cancellationToken = default)
    {
        return await ChangeWindowStateAsync(handle, WindowAction.Restore, NativeConstants.SW_RESTORE, cancellationToken);
    }

    /// <summary>
    /// Closes a window by sending WM_CLOSE message.
    /// </summary>
    /// <param name="handle">The window handle.</param>
    /// <param name="discardChanges">If true, automatically dismisses save confirmation dialogs by clicking 'Don't Save'.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The result of the close operation.</returns>
    public async Task<WindowManagementResult> CloseWindowAsync(
        nint handle,
        bool discardChanges = false,
        CancellationToken cancellationToken = default)
    {
        if (handle == IntPtr.Zero)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.InvalidHandle,
                "Invalid window handle (zero)");
        }

        // Verify window exists
        var windowInfo = await _enumerator.GetWindowInfoAsync(handle, cancellationToken);
        if (windowInfo is null)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.WindowNotFound,
                $"Window with handle {handle} not found");
        }

        // Send WM_CLOSE message
        bool posted = NativeMethods.PostMessage(handle, NativeConstants.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);

        if (!posted)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.CloseFailed,
                "Failed to send close message to window");
        }

        // If discardChanges is true, wait for and dismiss any save confirmation dialogs
        string? dismissError = null;
        if (discardChanges)
        {
            dismissError = await DismissSaveDialogAsync(handle, cancellationToken);
            // DismissSaveDialogAsync waits for dialog and clicks "Don't Save"
            // The window will close naturally when the dialog is dismissed
        }

        // Wait for the window to actually close (prevents race conditions with subsequent operations)
        // This follows FlaUI's pattern where Application.Close() waits for the process to exit
        // If the window remains open, report failure rather than claiming that the close succeeded.
        if (!await WaitForWindowToCloseAsync(handle, cancellationToken))
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.CloseFailed,
                $"Window {handle} did not close within {WindowCloseTimeout.TotalMilliseconds:F0}ms" +
                (dismissError is null ? string.Empty : $". {dismissError}"));
        }

        return WindowManagementResult.CreateWindowSuccess(windowInfo);
    }

    /// <summary>
    /// Waits for a window to close after WM_CLOSE has been sent.
    /// Returns when the window no longer exists or timeout is reached.
    /// </summary>
    private static async Task<bool> WaitForWindowToCloseAsync(nint handle, CancellationToken cancellationToken)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        while (stopwatch.Elapsed < WindowCloseTimeout)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Check if window still exists
            if (!NativeMethods.IsWindow(handle))
            {
                return true;
            }

            await Task.Delay(WindowClosePollIntervalMs, cancellationToken);
        }

        return !NativeMethods.IsWindow(handle);
    }

    /// <summary>
    /// Attempts to dismiss a save confirmation dialog by activating its "Don't Save" button.
    /// </summary>
    private async Task<string?> DismissSaveDialogAsync(nint parentHandle, CancellationToken cancellationToken)
    {
        // If automation service is not available, we can't dismiss dialogs
        if (_automationService == null)
        {
            return "UI Automation is unavailable to dismiss the save dialog";
        }

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        string? lastError = null;
        var foundDialog = false;

        while (stopwatch.Elapsed < SaveDialogTimeout)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Check if the parent window is still valid (it may have closed without a dialog)
            if (!NativeMethods.IsWindow(parentHandle))
            {
                return null;
            }

            var dialogHandle = NativeMethods.GetWindow(parentHandle, NativeConstants.GW_ENABLEDPOPUP);
            if (dialogHandle == 0 || dialogHandle == parentHandle)
            {
                await Task.Delay(SaveDialogPollInterval, cancellationToken);
                continue;
            }

            foundDialog = true;
            var dialogWindowHandle = dialogHandle.ToString();

            // Try to find and click "Don't Save" button using UI Automation
            // We search for common "Don't Save" button patterns:
            // - Windows 11: Button with AutomationId "SecondaryButton"
            // - Windows 10: Button with AutomationId "CommandButton_7"
            // - Generic: Button with name containing "Don't Save" or "No"

            // Try Windows 11 pattern first (SecondaryButton)
            var result = await FindAndActivateDialogButtonAsync(new ElementQuery
            {
                WindowHandle = dialogWindowHandle,
                AutomationId = "SecondaryButton",
                ControlType = "Button",
                TimeoutMs = 0
            }, cancellationToken);

            if (result.Success && await WaitForWindowToCloseAsync(dialogHandle, cancellationToken))
            {
                return null;
            }
            lastError = result.ErrorMessage;

            // Try Windows 10 pattern (CommandButton_7)
            result = await FindAndActivateDialogButtonAsync(new ElementQuery
            {
                WindowHandle = dialogWindowHandle,
                AutomationId = "CommandButton_7",
                ControlType = "Button",
                TimeoutMs = 0
            }, cancellationToken);

            if (result.Success && await WaitForWindowToCloseAsync(dialogHandle, cancellationToken))
            {
                return null;
            }
            lastError = result.ErrorMessage;

            // Try generic pattern: button containing "Don't" (handles "Don't Save", "Don't save", etc.)
            // Note: We use "t save" to avoid apostrophe encoding issues (Unicode ' vs ASCII ')
            result = await FindAndActivateDialogButtonAsync(new ElementQuery
            {
                WindowHandle = dialogWindowHandle,
                NameContains = "t save",
                ControlType = "Button",
                TimeoutMs = 0
            }, cancellationToken);

            if (result.Success && await WaitForWindowToCloseAsync(dialogHandle, cancellationToken))
            {
                return null;
            }
            lastError = result.ErrorMessage;

            // Also try "No" button (common in some dialogs)
            // Note: MessageBox buttons use "&No" with ampersand accelerator key
            result = await FindAndActivateDialogButtonAsync(new ElementQuery
            {
                WindowHandle = dialogWindowHandle,
                Name = "&No",
                ControlType = "Button",
                TimeoutMs = 0
            }, cancellationToken);

            if (result.Success && await WaitForWindowToCloseAsync(dialogHandle, cancellationToken))
            {
                return null;
            }
            lastError = result.ErrorMessage;

            // Also try without ampersand for non-MessageBox dialogs
            result = await FindAndActivateDialogButtonAsync(new ElementQuery
            {
                WindowHandle = dialogWindowHandle,
                Name = "No",
                ControlType = "Button",
                TimeoutMs = 0
            }, cancellationToken);

            if (result.Success && await WaitForWindowToCloseAsync(dialogHandle, cancellationToken))
            {
                return null;
            }
            lastError = result.ErrorMessage;

            await Task.Delay(SaveDialogPollInterval, cancellationToken);
        }

        return foundDialog
            ? $"Save dialog {lastError ?? "could not be dismissed"}"
            : "No enabled save dialog was found";
    }

    private async Task<UIAutomationResult> FindAndActivateDialogButtonAsync(
        ElementQuery query,
        CancellationToken cancellationToken)
    {
        var findResult = await _automationService!.FindElementsAsync(query, cancellationToken);
        var element = findResult.Items?.FirstOrDefault();
        if (!findResult.Success || element is null)
        {
            return findResult;
        }

        var invokeResult = await _automationService.InvokePatternAsync(
            element.Id,
            "Invoke",
            value: null,
            cancellationToken);
        return invokeResult.Success
            ? invokeResult
            : await _automationService.FindAndClickAsync(query, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<WindowManagementResult> MoveWindowAsync(
        nint handle,
        int x,
        int y,
        CancellationToken cancellationToken = default)
    {
        if (handle == IntPtr.Zero)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.InvalidHandle,
                "Invalid window handle (zero)");
        }

        var windowInfo = await _enumerator.GetWindowInfoAsync(handle, cancellationToken);
        if (windowInfo is null)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.WindowNotFound,
                $"Window with handle {handle} not found");
        }

        // Use SetWindowPos with SWP_NOSIZE to move without resizing
        bool success = NativeMethods.SetWindowPos(
            handle,
            IntPtr.Zero,
            x, y,
            0, 0,  // Ignored with SWP_NOSIZE
            NativeConstants.SWP_NOSIZE | NativeConstants.SWP_NOZORDER | NativeConstants.SWP_NOACTIVATE);

        if (!success)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.MoveFailed,
                "Failed to move window");
        }

        // Get updated window info
        var updatedInfo = await _enumerator.GetWindowInfoAsync(handle, cancellationToken);
        return WindowManagementResult.CreateWindowSuccess(updatedInfo ?? windowInfo);
    }

    /// <inheritdoc/>
    public async Task<WindowManagementResult> ResizeWindowAsync(
        nint handle,
        int width,
        int height,
        CancellationToken cancellationToken = default)
    {
        if (handle == IntPtr.Zero)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.InvalidHandle,
                "Invalid window handle (zero)");
        }

        if (width <= 0 || height <= 0)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.InvalidCoordinates,
                $"Invalid dimensions: width={width}, height={height}. Both must be positive.");
        }

        var windowInfo = await _enumerator.GetWindowInfoAsync(handle, cancellationToken);
        if (windowInfo is null)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.WindowNotFound,
                $"Window with handle {handle} not found");
        }

        // Use SetWindowPos with SWP_NOMOVE to resize without moving
        bool success = NativeMethods.SetWindowPos(
            handle,
            IntPtr.Zero,
            0, 0,  // Ignored with SWP_NOMOVE
            width, height,
            NativeConstants.SWP_NOMOVE | NativeConstants.SWP_NOZORDER | NativeConstants.SWP_NOACTIVATE);

        if (!success)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.ResizeFailed,
                "Failed to resize window");
        }

        // Get updated window info
        var updatedInfo = await _enumerator.GetWindowInfoAsync(handle, cancellationToken);
        return WindowManagementResult.CreateWindowSuccess(updatedInfo ?? windowInfo);
    }

    /// <inheritdoc/>
    public async Task<WindowManagementResult> SetBoundsAsync(
        nint handle,
        WindowBounds bounds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bounds);

        if (handle == IntPtr.Zero)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.InvalidHandle,
                "Invalid window handle (zero)");
        }

        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.InvalidCoordinates,
                $"Invalid dimensions: width={bounds.Width}, height={bounds.Height}. Both must be positive.");
        }

        var windowInfo = await _enumerator.GetWindowInfoAsync(handle, cancellationToken);
        if (windowInfo is null)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.WindowNotFound,
                $"Window with handle {handle} not found");
        }

        // Use SetWindowPos for atomic move+resize
        bool success = NativeMethods.SetWindowPos(
            handle,
            IntPtr.Zero,
            bounds.X, bounds.Y,
            bounds.Width, bounds.Height,
            NativeConstants.SWP_NOZORDER | NativeConstants.SWP_NOACTIVATE);

        if (!success)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.MoveFailed,
                "Failed to set window bounds");
        }

        // Get updated window info
        var updatedInfo = await _enumerator.GetWindowInfoAsync(handle, cancellationToken);
        return WindowManagementResult.CreateWindowSuccess(updatedInfo ?? windowInfo);
    }

    /// <inheritdoc/>
    public async Task<WindowManagementResult> WaitForWindowAsync(
        string title,
        bool useRegex = false,
        int? timeoutMs = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(title))
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.MissingRequiredParameter,
                "Title is required for wait_for operation");
        }

        int timeout = timeoutMs ?? DefaultWaitForTimeoutMs;
        int pollInterval = 250; // Poll every 250ms
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        while (stopwatch.ElapsedMilliseconds < timeout)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var windows = await _enumerator.FindWindowsAsync(title, null, useRegex, null, cancellationToken);
                if (windows.Count > 0)
                {
                    var remaining = TimeSpan.FromMilliseconds(Math.Max(0, timeout - stopwatch.ElapsedMilliseconds));
                    var window = await AddAutomationIdAsync(windows[0], cancellationToken, remaining);
                    return WindowManagementResult.CreateWindowSuccess(window);
                }
            }
            catch (System.Text.RegularExpressions.RegexParseException ex)
            {
                return WindowManagementResult.CreateFailure(
                    WindowManagementErrorCode.InvalidRegexPattern,
                    $"Invalid regex pattern: {ex.Message}");
            }

            await Task.Delay(pollInterval, cancellationToken);
        }
        return WindowManagementResult.CreateFailure(
            WindowManagementErrorCode.Timeout,
            $"Timeout waiting for window matching '{title}' after {timeout}ms");
    }

    private async Task<WindowManagementResult> ChangeWindowStateAsync(
        nint handle,
        WindowAction action,
        int showCommand,
        CancellationToken cancellationToken)
    {
        if (handle == IntPtr.Zero)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.InvalidHandle,
                "Invalid window handle (zero)");
        }

        var windowInfo = await _enumerator.GetWindowInfoAsync(handle, cancellationToken);
        if (windowInfo is null)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.WindowNotFound,
                $"Window with handle {handle} not found");
        }

        NativeMethods.ShowWindow(handle, showCommand);

        _ = await DeterministicWait.UntilAsync(
            () => action switch
            {
                WindowAction.Minimize => NativeMethods.IsIconic(handle),
                WindowAction.Maximize => NativeMethods.IsZoomed(handle),
                WindowAction.Restore => !NativeMethods.IsIconic(handle) && !NativeMethods.IsZoomed(handle),
                _ => true
            },
            TimeSpan.FromMilliseconds(500),
            TimeSpan.FromMilliseconds(25),
            cancellationToken: cancellationToken);

        // Get updated window info
        var updatedInfo = await _enumerator.GetWindowInfoAsync(handle, cancellationToken);

        string actionName = action.ToString().ToLowerInvariant();
        return WindowManagementResult.CreateWindowSuccess(updatedInfo ?? windowInfo);
    }

    /// <inheritdoc/>
    public async Task<WindowManagementResult> MoveToMonitorAsync(
        nint handle,
        int monitorIndex,
        CancellationToken cancellationToken = default)
    {
        if (handle == IntPtr.Zero)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.InvalidHandle,
                "Invalid window handle (zero)");
        }

        // Get target monitor info
        var targetMonitor = _monitorService.GetMonitor(monitorIndex);
        if (targetMonitor == null)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.InvalidCoordinates,
                $"Invalid monitor index: {monitorIndex}. Available monitors: 0-{_monitorService.MonitorCount - 1}");
        }

        // Get current window info
        var windowInfo = await _enumerator.GetWindowInfoAsync(handle, cancellationToken);
        if (windowInfo is null)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.WindowNotFound,
                $"Window with handle {handle} not found");
        }

        // Calculate new position: center the window on the target monitor
        // while preserving the window size
        // Note: Width/Height are the logical dimensions that match the coordinate system
        int newX = targetMonitor.X + (targetMonitor.Width - windowInfo.Bounds.Width) / 2;
        int newY = targetMonitor.Y + (targetMonitor.Height - windowInfo.Bounds.Height) / 2;

        // Ensure the window fits within the monitor bounds
        if (newX < targetMonitor.X)
        {
            newX = targetMonitor.X;
        }

        if (newY < targetMonitor.Y)
        {
            newY = targetMonitor.Y;
        }

        // If window is larger than monitor, position at monitor origin
        if (windowInfo.Bounds.Width > targetMonitor.Width)
        {
            newX = targetMonitor.X;
        }

        if (windowInfo.Bounds.Height > targetMonitor.Height)
        {
            newY = targetMonitor.Y;
        }

        // Move the window
        bool success = NativeMethods.SetWindowPos(
            handle,
            IntPtr.Zero,
            newX, newY,
            0, 0,  // Don't change size
            NativeConstants.SWP_NOSIZE | NativeConstants.SWP_NOZORDER | NativeConstants.SWP_NOACTIVATE);

        if (!success)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.MoveFailed,
                "Failed to move window to target monitor");
        }

        // Get updated window info
        var updatedInfo = await _enumerator.GetWindowInfoAsync(handle, cancellationToken);
        return WindowManagementResult.CreateWindowSuccess(updatedInfo ?? windowInfo);
    }

    /// <inheritdoc/>
    public async Task<WindowManagementResult> GetWindowStateAsync(
        nint handle,
        CancellationToken cancellationToken = default)
    {
        if (handle == IntPtr.Zero)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.InvalidHandle,
                "Invalid window handle (zero)");
        }

        // Check for secure desktop
        if (_secureDesktopDetector.IsSecureDesktopActive())
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.SecureDesktopActive,
                "Secure desktop (UAC prompt or lock screen) is active");
        }

        var windowInfo = await _enumerator.GetWindowInfoAsync(handle, cancellationToken);
        if (windowInfo is null)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.WindowNotFound,
                $"Window with handle {handle} not found");
        }
        return WindowManagementResult.CreateWindowSuccess(windowInfo);
    }

    /// <inheritdoc/>
    public async Task<WindowManagementResult> WaitForStateAsync(
        nint handle,
        WindowState targetState,
        int? timeoutMs = null,
        CancellationToken cancellationToken = default)
    {
        if (handle == IntPtr.Zero)
        {
            return WindowManagementResult.CreateFailure(
                WindowManagementErrorCode.InvalidHandle,
                "Invalid window handle (zero)");
        }

        var timeout = timeoutMs ?? 5000;
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        const int pollIntervalMs = 100;

        while (stopwatch.ElapsedMilliseconds < timeout)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var windowInfo = await _enumerator.GetWindowInfoAsync(handle, cancellationToken);
            if (windowInfo is null)
            {
                return WindowManagementResult.CreateFailure(
                    WindowManagementErrorCode.WindowNotFound,
                    $"Window with handle {handle} not found while waiting for state");
            }

            if (windowInfo.State == targetState)
            {
                return WindowManagementResult.CreateWindowSuccess(windowInfo);
            }

            await Task.Delay(pollIntervalMs, cancellationToken);
        }

        // Timeout - get final state for error message
        var finalInfo = await _enumerator.GetWindowInfoAsync(handle, cancellationToken);
        var currentState = finalInfo?.State.ToString() ?? "unknown";
        return WindowManagementResult.CreateFailure(
            WindowManagementErrorCode.Timeout,
            $"Timeout after {timeout}ms waiting for window to reach state '{targetState}'. Current state: '{currentState}'");
    }

    /// <inheritdoc/>
    public Task<Models.WindowInfo?> GetWindowInfoAsync(
        nint handle,
        CancellationToken cancellationToken = default)
    {
        return _enumerator.GetWindowInfoAsync(handle, cancellationToken);
    }
}

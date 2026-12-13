using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Sbroenne.WindowsMcp.Native;
using Sbroenne.WindowsMcp.Serialization;
using Sbroenne.WindowsMcp.Utilities;

namespace Sbroenne.WindowsMcp.Tools;

/// <summary>
/// MCP tool for controlling keyboard input on Windows.
/// </summary>
[McpServerToolType]
public static partial class KeyboardControlTool
{
    /// <summary>
    /// For supported Save As dialogs, file_save can fill the filename and click Save. Inspect and answer remaining prompts explicitly.
    /// Sends keyboard input to a specific window. The window is activated before input is sent,
    /// except that key_up and release_all do not require a live target window.
    /// Best for: typing text, hotkeys (key='s', modifiers='ctrl'), special keys.
    /// For typing into a specific UI element by name/automationId, use ui_type instead.
    /// Keywords: keyboard, type, press key, hotkey, shortcut, key combination, ctrl, alt, shift,
    /// enter, tab, escape, function keys, send keys, key sequence, keystroke.
    /// </summary>
    /// <remarks>
    /// Supports type (text), press (key), key_down, key_up, sequence, release_all, get_keyboard_layout, and wait_for_idle actions. WARNING: Do NOT put modifiers in the 'key' parameter (e.g., 'Ctrl+S' is WRONG). Use key='s', modifiers='ctrl'. ⚠️ FOR SAVE: Use file_save tool - it handles Save As dialogs!
    /// </remarks>
    /// <param name="windowHandle">Window handle as decimal string (from app() or window_management 'find'). REQUIRED; ignored by key_up and release_all.</param>
    /// <param name="action">The keyboard action: type, press, key_down, key_up, sequence, release_all, get_keyboard_layout, or wait_for_idle.</param>
    /// <param name="text">Text to type (required for type action). Uses paced input, with per-character acknowledgement in supported live-text editors. Other controls return an observation warning: read back the result. The timeout includes pacing time; cancellation can leave partial text.</param>
    /// <param name="key">The MAIN key to press (for press, key_down, key_up actions). Examples: enter, tab, escape, f1, a, s, c, v, copilot. For Ctrl+S, this is 's' (not 'ctrl').</param>
    /// <param name="modifiers">Modifier keys HELD during the key press: ctrl, shift, alt, win (comma-separated). For Ctrl+S: key='s', modifiers='ctrl'. For Ctrl+Shift+S: key='s', modifiers='ctrl,shift'.</param>
    /// <param name="repeat">Number of times to repeat key press (default: 1, for press action).</param>
    /// <param name="sequence">JSON array for sequence action. Format: [{"key":"f","modifiers":"alt"},{"key":"s"}] for Alt+F then S. Modifiers: "ctrl", "shift", "alt", "win" (or numbers: 1,2,4,8).</param>
    /// <param name="interKeyDelayMs">Delay between keys in sequence (milliseconds).</param>
    /// <param name="clearFirst">For type action only: If true, clears the current field content before typing by sending Ctrl+A (select all) followed by the new text.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A call result containing a text content block with the JSON payload including success status, operation details, and 'target_window' (handle, title, process_name) showing which window received the input. <c>IsError</c> reflects operation success.</returns>
    [McpServerTool(Name = "keyboard_control", Title = "Keyboard Control", Destructive = true, OpenWorld = false)]
    public static async partial Task<CallToolResult> ExecuteAsync(
        string windowHandle,
        KeyboardAction action,
        [DefaultValue(null)] string? text,
        [DefaultValue(null)] string? key,
        [DefaultValue(null)] string? modifiers,
        [DefaultValue(1)] int repeat,
        [DefaultValue(null)] string? sequence,
        [DefaultValue(null)] int? interKeyDelayMs,
        [DefaultValue(false)] bool clearFirst,
        CancellationToken cancellationToken)
    {
        var timeoutMs = action == KeyboardAction.Type
            ? Input.KeyboardInputService.GetTextTimeoutMs(text?.Length ?? 0, WindowsToolsBase.TimeoutMs)
            : WindowsToolsBase.TimeoutMs;
        try
        {
            var releasesKeys = action is KeyboardAction.KeyUp or KeyboardAction.ReleaseAll;
            var handle = IntPtr.Zero;
            if (string.IsNullOrWhiteSpace(windowHandle))
            {
                return ToCallToolResult(
                    KeyboardControlResult.CreateFailure(
                        KeyboardControlErrorCode.MissingRequiredParameter,
                        "windowHandle is required. Get it from app() or window_management(action='find')."));
            }

            if (!releasesKeys)
            {
                if (!long.TryParse(windowHandle, out var handleValue) || handleValue == 0)
                {
                    return ToCallToolResult(
                        KeyboardControlResult.CreateFailure(
                            KeyboardControlErrorCode.InvalidAction,
                            $"Invalid windowHandle '{windowHandle}'. Must be a non-zero decimal number from app() or window_management."));
                }

                handle = new IntPtr(handleValue);
            }

            // Text pacing is additional to the configured operation budget.
            using var timeoutCts = new CancellationTokenSource(timeoutMs);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
            var linkedToken = linkedCts.Token;

            if (!releasesKeys)
            {
                var activationResult = await WindowsToolsBase.WindowService.ActivateWindowAsync(handle, linkedToken);
                if (!activationResult.Success)
                {
                    return ToCallToolResult(
                        KeyboardControlResult.CreateFailure(
                            KeyboardControlErrorCode.WrongTargetWindow,
                            $"Failed to activate window {windowHandle}: {activationResult.Error}"));
                }

                var activated = await DeterministicWait.UntilAsync(
                    () => NativeMethods.GetForegroundWindow() == handle,
                    TimeSpan.FromMilliseconds(500),
                    TimeSpan.FromMilliseconds(25),
                    cancellationToken: linkedToken);
                if (!activated)
                {
                    return ToCallToolResult(
                        KeyboardControlResult.CreateFailure(
                            KeyboardControlErrorCode.WrongTargetWindow,
                            $"Window {windowHandle} did not become the foreground window."));
                }
            }

            KeyboardControlResult operationResult;

            switch (action)
            {
                case KeyboardAction.Type:
                    operationResult = await HandleTypeAsync(text, clearFirst, handle, linkedToken);
                    break;

                case KeyboardAction.Press:
                    operationResult = await HandlePressAsync(key, modifiers, repeat, handle, linkedToken);
                    break;

                case KeyboardAction.KeyDown:
                    operationResult = await HandleKeyDownAsync(key, handle, linkedToken);
                    break;

                case KeyboardAction.KeyUp:
                    operationResult = await HandleKeyUpAsync(key, linkedToken);
                    break;

                case KeyboardAction.Sequence:
                    operationResult = await HandleSequenceAsync(sequence, interKeyDelayMs, handle, linkedToken);
                    break;

                case KeyboardAction.ReleaseAll:
                    operationResult = await HandleReleaseAllAsync(linkedToken);
                    break;

                case KeyboardAction.GetKeyboardLayout:
                    operationResult = await HandleGetKeyboardLayoutAsync(linkedToken);
                    break;

                case KeyboardAction.WaitForIdle:
                    operationResult = await HandleWaitForIdleAsync(linkedToken);
                    break;

                default:
                    operationResult = KeyboardControlResult.CreateFailure(
                        KeyboardControlErrorCode.InvalidAction,
                        $"Unknown action: '{action}'");
                    break;
            }

            // For successful operations that send input, attach the target window info
            if (operationResult.Success &&
                action is not (KeyboardAction.GetKeyboardLayout or KeyboardAction.WaitForIdle or KeyboardAction.KeyUp or KeyboardAction.ReleaseAll))
            {
                operationResult = await AttachTargetWindowInfoAsync(operationResult, linkedToken);
            }

            return ToCallToolResult(operationResult);
        }
        catch (OperationCanceledException)
        {
            return ToCallToolResult(
                KeyboardControlResult.CreateFailure(
                    KeyboardControlErrorCode.OperationTimeout,
                    $"Operation timed out or was cancelled (timeout budget: {timeoutMs}ms). Text may be partially entered."));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ErrorResult(WindowsToolsBase.SerializeToolError("keyboard_control", ex));
        }
    }

    /// <summary>
    /// Converts a keyboard control result into an MCP call result. <see cref="CallToolResult.IsError"/>
    /// mirrors <see cref="KeyboardControlResult.Success"/>.
    /// </summary>
    private static CallToolResult ToCallToolResult(KeyboardControlResult result) =>
        new()
        {
            Content = [new TextContentBlock { Text = JsonSerializer.Serialize(result, WindowsToolsBase.JsonOptions) }],
            IsError = !result.Success
        };

    /// <summary>
    /// Wraps a pre-serialized JSON error payload in a failed call result.
    /// </summary>
    private static CallToolResult ErrorResult(string json) =>
        new()
        {
            Content = [new TextContentBlock { Text = json }],
            IsError = true
        };

    private static async Task<KeyboardControlResult> HandleTypeAsync(
        string? text,
        bool clearFirst,
        nint expectedForegroundWindow,
        CancellationToken cancellationToken)
    {
        // Check for secure desktop
        if (WindowsToolsBase.SecureDesktopDetector.IsSecureDesktopActive())
        {
            return KeyboardControlResult.CreateFailure(
                KeyboardControlErrorCode.SecureDesktopActive,
                "Cannot send keyboard input when secure desktop (UAC prompt, lock screen) is active");
        }

        // Check whether the foreground window is above our integrity level.
        if (IsForegroundWindowAtHigherIntegrity())
        {
            return KeyboardControlResult.CreateFailure(
                KeyboardControlErrorCode.ElevatedProcessTarget,
                "Cannot send keyboard input to an elevated (administrator) window. Run this tool as administrator or interact with a non-elevated window.");
        }

        // If clearFirst is true, select all existing content first (Ctrl+A)
        if (clearFirst)
        {
            var selectAllResult = await WindowsToolsBase.KeyboardInputService.PressKeyAsync(
                "a",
                ModifierKey.Ctrl,
                1,
                expectedForegroundWindow,
                cancellationToken);
            if (!selectAllResult.Success)
            {
                return KeyboardControlResult.CreateFailure(
                    selectAllResult.ErrorCode,
                    $"Failed to select all before typing: {selectAllResult.Error}");
            }

            _ = await WindowsToolsBase.KeyboardInputService.WaitForIdleAsync(cancellationToken);
        }

        // Normalize Windows file paths: convert forward slashes to backslashes
        var normalizedText = PathNormalizer.NormalizeWindowsPath(text);

        return await WindowsToolsBase.KeyboardInputService.TypeTextAsync(
            normalizedText,
            expectedForegroundWindow,
            cancellationToken);
    }

    private static async Task<KeyboardControlResult> HandlePressAsync(
        string? key,
        string? modifiers,
        int repeat,
        nint expectedForegroundWindow,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return KeyboardControlResult.CreateFailure(
                KeyboardControlErrorCode.MissingRequiredParameter,
                "The 'key' parameter is required for press action");
        }

        if (WindowsToolsBase.SecureDesktopDetector.IsSecureDesktopActive())
        {
            return KeyboardControlResult.CreateFailure(
                KeyboardControlErrorCode.SecureDesktopActive,
                "Cannot send keyboard input when secure desktop (UAC prompt, lock screen) is active");
        }

        if (IsForegroundWindowAtHigherIntegrity())
        {
            return KeyboardControlResult.CreateFailure(
                KeyboardControlErrorCode.ElevatedProcessTarget,
                "Cannot send keyboard input to an elevated (administrator) window. Run this tool as administrator or interact with a non-elevated window.");
        }

        var modifierKey = ParseModifiers(modifiers);
        var result = await WindowsToolsBase.KeyboardInputService.PressKeyAsync(
            key,
            modifierKey,
            repeat,
            expectedForegroundWindow,
            cancellationToken);

        if (result.Success)
        {
            result = AddFileSaveHintIfNeeded(key, modifierKey, result);
        }

        return result;
    }

    private static KeyboardControlResult AddFileSaveHintIfNeeded(string key, ModifierKey modifiers, KeyboardControlResult result)
    {
        var keyLower = key.ToLowerInvariant();
        var isCtrlS = keyLower == "s" && modifiers.HasFlag(ModifierKey.Ctrl);
        var isAltF = keyLower == "f" && modifiers.HasFlag(ModifierKey.Alt);

        if (isCtrlS)
        {
            return result with
            {
                Hint = "Inspect the current save state before sending more input. file_save(triggerMode='wait') can fill an open Save As dialog; overwrite and error prompts require an explicit decision."
            };
        }

        if (isAltF)
        {
            return result with
            {
                Hint = "Inspect the open menu or dialog before choosing the next action."
            };
        }

        return result;
    }

    private static async Task<KeyboardControlResult> HandleKeyDownAsync(
        string? key,
        nint expectedForegroundWindow,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return KeyboardControlResult.CreateFailure(
                KeyboardControlErrorCode.MissingRequiredParameter,
                "The 'key' parameter is required for key_down action");
        }

        if (WindowsToolsBase.SecureDesktopDetector.IsSecureDesktopActive())
        {
            return KeyboardControlResult.CreateFailure(
                KeyboardControlErrorCode.SecureDesktopActive,
                "Cannot send keyboard input when secure desktop (UAC prompt, lock screen) is active");
        }

        if (IsForegroundWindowAtHigherIntegrity())
        {
            return KeyboardControlResult.CreateFailure(
                KeyboardControlErrorCode.ElevatedProcessTarget,
                "Cannot send keyboard input to an elevated (administrator) window. Run this tool as administrator or interact with a non-elevated window.");
        }

        return await WindowsToolsBase.KeyboardInputService.KeyDownAsync(
            key,
            expectedForegroundWindow,
            cancellationToken);
    }

    private static async Task<KeyboardControlResult> HandleKeyUpAsync(
        string? key,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return KeyboardControlResult.CreateFailure(
                KeyboardControlErrorCode.MissingRequiredParameter,
                "The 'key' parameter is required for key_up action");
        }

        return await WindowsToolsBase.KeyboardInputService.KeyUpAsync(
            key,
            cancellationToken);
    }

    private static async Task<KeyboardControlResult> HandleSequenceAsync(
        string? sequenceJson,
        int? interKeyDelayMs,
        nint expectedForegroundWindow,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(sequenceJson))
        {
            return KeyboardControlResult.CreateFailure(
                KeyboardControlErrorCode.MissingRequiredParameter,
                "The 'sequence' parameter is required for sequence action");
        }

        if (WindowsToolsBase.SecureDesktopDetector.IsSecureDesktopActive())
        {
            return KeyboardControlResult.CreateFailure(
                KeyboardControlErrorCode.SecureDesktopActive,
                "Cannot send keyboard input when secure desktop (UAC prompt, lock screen) is active");
        }

        if (IsForegroundWindowAtHigherIntegrity())
        {
            return KeyboardControlResult.CreateFailure(
                KeyboardControlErrorCode.ElevatedProcessTarget,
                "Cannot send keyboard input to an elevated (administrator) window. Run this tool as administrator or interact with a non-elevated window.");
        }

        IReadOnlyList<KeySequenceItem> sequence;
        try
        {
            sequence = JsonSerializer.Deserialize<List<KeySequenceItem>>(sequenceJson, McpJsonOptions.Default) ?? [];
        }
        catch (JsonException ex)
        {
            return KeyboardControlResult.CreateFailure(
                KeyboardControlErrorCode.InvalidAction,
                $"Invalid sequence JSON: {ex.Message}. CORRECT FORMAT: JSON array with 'key' property.");
        }

        var result = await WindowsToolsBase.KeyboardInputService.ExecuteSequenceAsync(
            sequence,
            interKeyDelayMs,
            expectedForegroundWindow,
            cancellationToken);

        if (result.Success)
        {
            result = AddSequenceFileSaveHintIfNeeded(sequence, result);
        }

        return result;
    }

    private static KeyboardControlResult AddSequenceFileSaveHintIfNeeded(IReadOnlyList<KeySequenceItem> sequence, KeyboardControlResult result)
    {
        var hasFileMenuPattern = sequence.Count > 0 &&
            sequence[0].Key.Equals("f", StringComparison.OrdinalIgnoreCase) &&
            sequence[0].Modifiers.HasFlag(ModifierKey.Alt);

        var hasCtrlS = sequence.Any(item =>
            item.Key.Equals("s", StringComparison.OrdinalIgnoreCase) &&
            item.Modifiers.HasFlag(ModifierKey.Ctrl));

        var hasLegacySaveAs = sequence.Count >= 2 &&
            hasFileMenuPattern &&
            sequence.Any(item => item.Key.Equals("a", StringComparison.OrdinalIgnoreCase));

        var hasLegacySave = sequence.Count >= 2 &&
            hasFileMenuPattern &&
            sequence.Skip(1).Any(item => item.Key.Equals("s", StringComparison.OrdinalIgnoreCase));

        if (hasCtrlS || hasLegacySaveAs || hasLegacySave)
        {
            return result with
            {
                Hint = "Inspect the current save state before sending more input. Use file_save(triggerMode='wait') for an open Save As dialog, and answer any remaining prompt explicitly."
            };
        }

        if (hasFileMenuPattern)
        {
            return result with
            {
                Hint = "Inspect the open menu or dialog before choosing the next action."
            };
        }

        return result;
    }

    private static async Task<KeyboardControlResult> HandleReleaseAllAsync(CancellationToken cancellationToken)
    {
        return await WindowsToolsBase.KeyboardInputService.ReleaseAllKeysAsync(cancellationToken);
    }

    private static async Task<KeyboardControlResult> HandleGetKeyboardLayoutAsync(CancellationToken cancellationToken)
    {
        return await WindowsToolsBase.KeyboardInputService.GetKeyboardLayoutAsync(cancellationToken);
    }

    private static async Task<KeyboardControlResult> HandleWaitForIdleAsync(CancellationToken cancellationToken)
    {
        return await WindowsToolsBase.KeyboardInputService.WaitForIdleAsync(cancellationToken);
    }

    private static ModifierKey ParseModifiers(string? modifiers)
    {
        if (string.IsNullOrWhiteSpace(modifiers))
        {
            return ModifierKey.None;
        }

        var result = ModifierKey.None;
        var parts = modifiers.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var part in parts)
        {
            result |= part.ToLowerInvariant() switch
            {
                "ctrl" or "control" => ModifierKey.Ctrl,
                "shift" => ModifierKey.Shift,
                "alt" => ModifierKey.Alt,
                "win" or "windows" or "meta" => ModifierKey.Win,
                _ => ModifierKey.None
            };
        }

        return result;
    }

    private static bool IsForegroundWindowAtHigherIntegrity()
    {
        NativeMethods.GetCursorPos(out var cursorPos);
        return WindowsToolsBase.ElevationDetector.IsTargetAtHigherIntegrity(cursorPos.X, cursorPos.Y);
    }

    private static async Task<KeyboardControlResult> AttachTargetWindowInfoAsync(KeyboardControlResult result, CancellationToken cancellationToken)
    {
        try
        {
            var foregroundHandle = NativeMethods.GetForegroundWindow();
            if (foregroundHandle == IntPtr.Zero)
            {
                return result;
            }

            var windowInfo = await WindowsToolsBase.WindowEnumerator.GetWindowInfoAsync(foregroundHandle, cancellationToken);
            if (windowInfo == null)
            {
                return result;
            }

            return result with
            {
                TargetWindow = TargetWindowInfo.FromFullWindowInfo(windowInfo)
            };
        }
        catch
        {
            return result;
        }
    }
}
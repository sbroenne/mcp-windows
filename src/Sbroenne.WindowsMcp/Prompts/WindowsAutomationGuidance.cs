namespace Sbroenne.WindowsMcp.Prompts;

/// <summary>
/// Shared server-level guidance for the discoverable Windows MCP contract.
/// </summary>
public static class WindowsAutomationGuidance
{
    /// <summary>Resolve launch observations before using handle-based tools.</summary>
    public const string LaunchTargetInstructions =
        "Inspect launchStatus and window/windows. If the intended handle is missing or ambiguous, " +
        "use window_management to inspect candidates or rediscover the target; do not call handle-based tools yet. " +
        "Only after selecting the intended handle, verify content with ui_read/ui_wait. " +
        "possibleHandoff does not confirm delivery.";

    /// <summary>
    /// Gets the instructions returned during MCP initialization.
    /// </summary>
    public const string ServerInstructions =
        "## Windows MCP Server - Core Workflows\n\n" +
        "### 1. WINDOW TARGETING (Required First Step)\n" +
        "window_management(action='find', title='...') → returns handle\n" +
        "Use this handle for ALL subsequent operations. Never launch twice - reuse handles.\n\n" +
        "For app launches: " + LaunchTargetInstructions + "\n\n" +
        "### 2. UI INTERACTION (Preferred)\n" +
        "ui_snapshot(windowHandle='<handle>') - ORIENT FIRST: compact element tree. REPEATED-CHECK RULE: for before/after or any repeated inspection, you MUST explicitly pass mode='auto' on the first and every later snapshot; never omit mode or choose full. Use full only for one inspection. Use reset then auto to replace an older comparison. parentElementId revisits a known subtree id from an earlier snapshot/find; omit it to inspect the whole window.\n" +
        "ui_find(windowHandle='<handle>', name='...') - discover elements (name, controlType, coordinates)\n" +
        "For large windows or search_incomplete, use ui_find(windowHandle='<handle>', exactDepth=1) to discover immediate children, then search an observed container with parentElementId='<returned-id>'. Repeat shallow discovery inside that container if needed. Name/type/automationId filters choose matches; unmatched nodes still count toward the scan limit. Use ui_read with an observed elementId for just that control's text.\n" +
        "snapshotIncomplete=true means a snapshot left controls unchecked; snapshotWarning explains how to narrow it even without diagnostics. The partial tree is usable, but cannot prove absence or no changes. It has no comparison token; the next complete auto snapshot starts a fresh comparison. Attached snapshots report postActionSnapshotIncomplete and postActionWarning.\n" +
        "ui_click(windowHandle='<handle>', elementId='<observed-id>') - click a discovered element. Add doubleClick=true to double-click without coordinates.\n" +
        "Click success means dispatched, not application outcome verified. target is pre-action; postActionElement is a later observation, or postActionState='unavailable'. Renaming, self-disabling, or disappearing does not justify replay. Use a snapshot or bounded ui_wait for the expected state.\n" +
        "ui_type(windowHandle='<handle>', text='...', elementId='<observed-input-id>') - type into a discovered field\n" +
        "ui_select(windowHandle='<handle>', value='...', elementId='<observed-control-id>') - pick option text in a discovered combo box / list / tab\n" +
        "ui_read(windowHandle='<handle>', elementId='<observed-id>') - read only this element; no whole-window OCR fallback. Omit elementId for intentional whole-window text/OCR.\n" +
        "ui_read_table(windowHandle='<handle>', elementId='<observed-grid-id>') - extract this grid into structured rows + headers in ONE call (no OCR, no fallback grid)\n" +
        "file_save(windowHandle='<handle>', filePath='C:\\path\\file.txt') - save via Save As dialog\n" +
        "file_open(windowHandle='<handle>', filePath='C:\\path\\file.txt') - open an existing file via the Open dialog (file must exist)\n" +
        "File helpers do not retry dispatched actions or answer confirmation/error dialogs. On confirmation_required or an unverified result, inspect the existing dialog and choose the next action explicitly; do not blindly repeat the helper.\n" +
        "Works for: buttons, menus, text fields, checkboxes, combo boxes, standard controls.\n\n" +
        "### 2b. WAITING (No blind sleeps)\n" +
        "ui_wait(windowHandle='<handle>', mode='appear', nameContains='...') - wait for an element to appear\n" +
        "ui_wait(windowHandle='<handle>', mode='disappear', nameContains='...') - wait for a spinner/dialog to close\n" +
        "ui_wait(mode='state', elementId='...', desiredState='enabled') - wait until an element reaches a state\n\n" +
        "### 2c. BATCH & FUSION (Fewer round-trips)\n" +
        "ui_batch(windowHandle='<handle>', steps='[...]', stopOnError=true) - run many steps (find/click/type/select/wait/read/snapshot/key/mouse/polyline) in ONE call. Use for multi-field forms AND for canvas drawing instead of many separate calls.\n" +
        "Each batch step requires its matching enabled tool; key requires keyboard_control and mouse/polyline require mouse_control. A forbidden step rejects the entire batch before any action, even with stopOnError=false. Attached snapshots require ui_snapshot. Do not route around disabled tools.\n" +
        "ui_click(windowHandle='<handle>', elementId='<observed-id>', withSnapshot=true) - add withSnapshot=true to ui_click/ui_type/ui_select to inspect post-action state without another call; this does not verify an application outcome. Use snapshotMode='full' once, 'auto' for repeated checks, or 'reset' to begin a new comparison. Pass snapshotSince for a checked diff.\n\n" +
        "### 2d. CLIPBOARD (Fast bulk text IO)\n" +
        "clipboard(action='get') - read the clipboard text; clipboard(action='set', text='...') - write it; clipboard(action='clear').\n" +
        "Pair with copy/paste hotkeys: focus app, keyboard_control(key='c', modifiers='ctrl'), then clipboard(action='get'); or clipboard(action='set', text='...') then keyboard_control(key='v', modifiers='ctrl').\n\n" +
        "### 3. KEYBOARD\n" +
        "keyboard_control(windowHandle='<handle>', action='press', key='s', modifiers='ctrl') - hotkeys\n" +
        "keyboard_control(windowHandle='<handle>', action='type', text='...') - raw text input\n\n" +
        "key_up and release_all release held keys without activating a live window; windowHandle remains required but its value is ignored for these actions.\n\n" +
        "### 4. MOUSE OPERATIONS (Canvas/Drawing)\n" +
        "**CRITICAL: Never guess coordinates. Discover them first:**\n" +
        "1. ui_find(...) → returns bounding rectangles and click coordinates for elements\n" +
        "2. screenshot_control(annotate=true) → returns numbered element labels + click coordinates\n" +
        "3. mouse_control(action='drag', x=<discovered>, y=<discovered>, endX=..., endY=...)\n\n" +
        "**When to use mouse_control:**\n" +
        "- Canvas/drawing areas (no accessibility elements inside)\n" +
        "- Drag operations\n" +
        "- Custom controls ui_click can't click\n\n" +
        "**Multi-stroke drawing - use ui_batch, not N separate calls:**\n" +
        "ui_batch(windowHandle='<handle>', steps='[{\"action\":\"polyline\",\"points\":[[300,200],[500,200],[500,400],[300,200]]}, {\"action\":\"mouse\",\"mouseAction\":\"drag\",\"x\":600,\"y\":200,\"endX\":700,\"endY\":400}]')\n" +
        "- polyline presses once, traces every vertex, releases once - ONE continuous stroke, no pen lift at corners.\n" +
        "- mouse step coordinates are window-relative by default; add target='primary_screen' or monitorIndex for screen-relative.\n" +
        "- The window is auto-activated before each mouse step, so batches don't fail on lost focus.\n\n" +
        "**Hybrid workflow for drawing apps:**\n" +
        "- Use ui_click to click toolbar buttons (tools, colors)\n" +
        "- Use ui_find to get the canvas bounding rectangle\n" +
        "- Use ONE ui_batch with mouse/polyline steps inside canvas bounds for the drawing itself\n\n" +
        "### 5. VERIFICATION\n" +
        "screenshot_control(annotate=true) - see current state with element positions\n" +
        "ui_find(...) - confirm expected elements are present after an action";

    /// <summary>
    /// Adds the connected server's enabled tool set and deployment refresh guidance.
    /// </summary>
    /// <param name="enabledTools">The tools registered for this server session.</param>
    /// <returns>Server instructions with an authoritative capability list.</returns>
    public static string ForEnabledTools(IEnumerable<string> enabledTools)
    {
        ArgumentNullException.ThrowIfNull(enabledTools);
        var names = enabledTools.OrderBy(name => name, StringComparer.Ordinal).ToArray();
        return ServerInstructions + "\n\n" +
            "### Active tool capabilities\n" +
            $"Tools available in this server session: {string.Join(", ", names)}.\n" +
            "This list and tools/list are authoritative for this connection. Other examples above describe capabilities that may be disabled in this deployment. " +
            "Do not call an unavailable tool or route around a disabled tool; use only the tools listed by tools/list. " +
            "If a tool or parameter is missing or outdated, check the running server build and tool-filter configuration. Restart the server and reconnect the MCP client to load changed tool definitions.";
    }
}

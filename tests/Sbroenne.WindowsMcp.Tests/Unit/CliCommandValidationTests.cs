using Sbroenne.WindowsMcp.Cli;

namespace Sbroenne.WindowsMcp.Tests.Unit;

public sealed class CliCommandValidationTests
{
    [Theory]
    [InlineData("window", "list", null)]
    [InlineData("window", "list", "")]
    [InlineData("window", "list", "abc")]
    [InlineData("window", "list", "2147483648")]
    [InlineData("window", "find", "abc")]
    [InlineData("window-management", "find", "abc")]
    [InlineData("window", "list", "0")]
    [InlineData("window", "list", "-1")]
    public async Task Window_InvalidProcessId_ReturnsUsageBeforeDispatch(string group, string action, string? pid)
    {
        var arguments = new List<string> { group, action, "--title", "Editor", "--pid" };
        if (pid is not null)
        {
            arguments.Add(pid);
        }
        using var output = new StringWriter();
        using var error = new StringWriter();

        var code = await CommandDispatcher.DispatchAsync(
            ParsedArgs.Parse([.. arguments]), output, error, CancellationToken.None);

        Assert.Equal(2, code);
        Assert.Empty(output.ToString());
        Assert.Contains("--pid", error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("macro")]
    [InlineData("ui-macro")]
    public async Task RetiredMacro_ReturnsUnknownCommand(string group)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await CommandDispatcher.DispatchAsync(
            ParsedArgs.Parse([group, "list"]), output, error, CancellationToken.None);

        Assert.Equal(2, code);
        Assert.Contains($"unknown command '{group}'", error.ToString(), StringComparison.Ordinal);
        Assert.Empty(output.ToString());
        Assert.Null(HelpText.ForCommand(group));
        Assert.DoesNotContain("ui_macro", CliCommandCatalog.ToolToCommand.Keys);
    }

    [Fact]
    public void Help_DiagnosticsAreExplicitlyCommandScoped()
    {
        Assert.DoesNotContain("add --include-diagnostics to any command", HelpText.Tools, StringComparison.Ordinal);
        Assert.Contains("Diagnostics (not global)", HelpText.Tools, StringComparison.Ordinal);
        Assert.Contains("--diagnostics", HelpText.Tools, StringComparison.Ordinal);
        Assert.Contains("file-open", HelpText.Tools, StringComparison.Ordinal);
        Assert.Contains("file-save", HelpText.Tools, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("include-diagnostics")]
    [InlineData("diagnostics")]
    public void DiagnosticsAliases_AreAcceptedOnlyBySupportingNonUiGroups(string option)
    {
        foreach (var group in new[] { "file-open", "fileopen", "open", "file-save", "filesave", "save" })
        {
            Assert.Null(CommandDispatcher.ValidateNonUiOptions(ParsedArgs.Parse([group, "run", $"--{option}"])));
        }
        foreach (var group in new[] { "app", "window", "window-management", "keyboard", "mouse", "screenshot", "clipboard", "clip", "process", "proc" })
        {
            var error = CommandDispatcher.ValidateNonUiOptions(ParsedArgs.Parse([group, $"--{option}"]));
            Assert.Contains($"--{option}", error, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("app", null)]
    [InlineData("window", "close")]
    [InlineData("window-management", "close")]
    [InlineData("keyboard", "type")]
    [InlineData("mouse", "click")]
    [InlineData("screenshot", null)]
    [InlineData("clipboard", "clear")]
    [InlineData("clip", "clear")]
    [InlineData("file-save", null)]
    [InlineData("filesave", null)]
    [InlineData("save", null)]
    [InlineData("file-open", null)]
    [InlineData("fileopen", null)]
    [InlineData("open", null)]
    [InlineData("process", "kill")]
    [InlineData("proc", "kill")]
    public async Task UnknownOption_ReturnsUsageBeforeAnyToolDispatch(string group, string? action)
    {
        var arguments = new List<string> { group };
        if (action is not null)
        {
            arguments.Add(action);
        }
        arguments.Add("--typo");
        using var output = new StringWriter();
        using var error = new StringWriter();

        var code = await CommandDispatcher.DispatchAsync(ParsedArgs.Parse([.. arguments]), output, error, CancellationToken.None);

        Assert.Equal(2, code);
        Assert.Empty(output.ToString());
        Assert.Contains("--typo", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task App_WithPathAndUnknownOption_DoesNotLaunch()
    {
        // A nonexistent executable is deliberately safe even if validation regresses.
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await CommandDispatcher.DispatchAsync(
            ParsedArgs.Parse(["app", "--path", "nonexistent-review-test.exe", "--typo"]),
            output, error, CancellationToken.None);

        Assert.Equal(2, code);
        Assert.Empty(output.ToString());
        Assert.Contains("--typo", error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("app --program sample.exe --arguments=--new-window --cwd . --no-wait --timeout 500")]
    [InlineData("window-management move --window 123 --x 1 --y 2 --width 30 --height 40")]
    [InlineData("keyboard press --handle 123 --key enter --delay 1 --clear")]
    [InlineData("mouse drag --handle 123 --x 1 --y 2 --endx 3 --endy 4 --expected-title sample")]
    [InlineData("screenshot --action capture --out image.png --no-annotate --cursor --format png")]
    [InlineData("open --handle 123 --file example.txt --trigger none --timeout 500 --diagnostics")]
    [InlineData("save --handle 123 --file-path example.txt --diagnostics")]
    [InlineData("file-save --window 123 --path copy.txt --trigger-mode save_as")]
    [InlineData("file-save --window 123 --path copy.txt --trigger-mode wait")]
    [InlineData("proc list --sort memory --limit 5 --force")]
    [InlineData("clip set --text sample")]
    public void SupportedOptionsAndAliases_RemainAccepted(string command)
    {
        ArgumentNullException.ThrowIfNull(command);
        var parsed = ParsedArgs.Parse(command.Split(' '));

        Assert.Null(CommandDispatcher.ValidateNonUiOptions(parsed));
    }
}

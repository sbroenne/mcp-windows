using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Sbroenne.WindowsMcp.Cli;
using Sbroenne.WindowsMcp.Processes;
using Sbroenne.WindowsMcp.Processes.Tools;
using SysProcess = System.Diagnostics.Process;

namespace Sbroenne.WindowsMcp.Tests.Integration;

/// <summary>
/// Integration tests for process listing and termination. These spawn their own short-lived child
/// processes and only ever terminate those children (by pid, or by a uniquely-named copy for the
/// by-name path), so they never touch unrelated processes on a shared machine. They cover both the
/// <see cref="ProcessService"/> directly and the <c>wincli process</c> CLI adapter.
/// </summary>
public sealed class ProcessManagementIntegrationTests
{
    private static readonly JsonSerializerOptions ParseOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Spawns a headless process that stays alive for ~30s (a pinging cmd shell).</summary>
    private static SysProcess StartLongChild(string? executablePath = null)
    {
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = executablePath ?? "cmd.exe",
            Arguments = "/c ping -n 30 127.0.0.1",
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        var process = SysProcess.Start(psi);
        Assert.NotNull(process);
        return process!;
    }

    [Fact]
    public void List_IncludesASpawnedChild()
    {
        using var child = StartLongChild();
        try
        {
            var service = new ProcessService();
            var result = service.List(nameFilter: "cmd", limit: ProcessService.MaxListLimit);

            Assert.True(result.Success);
            Assert.Contains(result.Processes!, p => p.Pid == child.Id);
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
            }
        }
    }

    [Fact]
    public void Kill_ByPid_TerminatesSpawnedChild()
    {
        var child = StartLongChild();
        var service = new ProcessService();

        var result = service.Kill(pid: child.Id, force: true);

        Assert.True(result.Success, result.Error);
        Assert.NotNull(result.Killed);
        Assert.Contains(result.Killed!, p => p.Pid == child.Id);

        Assert.True(child.WaitForExit(5000), "child process did not exit after kill");
        Assert.True(child.HasExited);
        child.Dispose();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Kill_ByName_TerminatesOnlyTheUniquelyNamedCopy(bool useExeSuffix)
    {
        // Copy cmd.exe to a unique name so a by-name kill cannot collateral-hit other shells.
        var systemCmd = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
        var uniqueName = $"wincli-proc-test-{Guid.NewGuid():N}";
        var uniqueExe = Path.Combine(Path.GetTempPath(), uniqueName + ".exe");
        File.Copy(systemCmd, uniqueExe, overwrite: true);

        SysProcess? child = null;
        try
        {
            child = StartLongChild(uniqueExe);
            var service = new ProcessService();

            var name = useExeSuffix ? uniqueName.ToUpperInvariant() + ".EXE" : uniqueName;
            var result = service.Kill(name: name, force: true);

            Assert.True(result.Success, result.Error);
            Assert.Contains(result.Killed!, p => p.Pid == child.Id);
            Assert.True(child.WaitForExit(5000), "uniquely-named child did not exit after kill");
        }
        finally
        {
            if (child is not null)
            {
                if (!child.HasExited)
                {
                    child.Kill(entireProcessTree: true);
                }
                child.Dispose();
            }

            TryDelete(uniqueExe);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Kill_ByName_WithMultipleMatches_RefusesWithoutTerminating(bool force)
    {
        await WithNamedChildrenAsync(2, (name, children) =>
        {
            var result = new ProcessService().Kill(name: name, force: force);

            Assert.False(result.Success);
            Assert.All(children, child => Assert.False(child.HasExited));
            Assert.Contains("pid", result.Error, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("allInstances", result.Error, StringComparison.Ordinal);
            AssertCandidates(JsonSerializer.SerializeToElement(result), children);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Kill_ByName_AllInstances_TerminatesEveryOwnedMatch()
    {
        await WithNamedChildrenAsync(2, (name, children) =>
        {
            var result = new ProcessService().Kill(name: name, allInstances: true);

            Assert.True(result.Success, result.Error);
            Assert.Equal(2, result.Count);
            Assert.Equal(children.Select(child => child.Id).Order(), result.Killed!.Select(child => child.Pid).Order());
            Assert.All(children, child => Assert.True(child.WaitForExit(5000)));
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Kill_ByPid_TakesPrecedenceOverAmbiguousName(bool allInstances)
    {
        await WithNamedChildrenAsync(2, (name, children) =>
        {
            var result = new ProcessService().Kill(pid: children[0].Id, name: name, allInstances: allInstances);

            Assert.True(result.Success, result.Error);
            Assert.Equal(children[0].Id, Assert.Single(result.Killed!).Pid);
            Assert.True(children[0].WaitForExit(5000));
            Assert.False(children[1].HasExited);
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData("mcp")]
    [InlineData("process")]
    [InlineData("proc")]
    public async Task Kill_ByName_EntryPoints_RequireExplicitAllInstances(string route)
    {
        await WithNamedChildrenAsync(2, async (name, children) =>
        {
            foreach (var allInstances in new bool?[] { null, false })
            {
                using var refusal = await KillThroughEntryPointAsync(route, name, allInstances);
                AssertCandidates(refusal.RootElement, children);
                Assert.All(children, child => Assert.False(child.HasExited));
            }

            using var success = await KillThroughEntryPointAsync(route, name, allInstances: true);
            Assert.True(success.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal(2, success.RootElement.GetProperty("count").GetInt32());
            Assert.Equal(
                children.Select(child => child.Id).Order(),
                success.RootElement.GetProperty("killed").EnumerateArray().Select(child => child.GetProperty("pid").GetInt32()).Order());
            Assert.All(children, child => Assert.True(child.WaitForExit(5000)));
        });
    }

    [Theory]
    [InlineData("false")]
    [InlineData(" FALSE ")]
    [InlineData("0")]
    public async Task Cli_ProcessKill_AllInstancesFalse_RefusesMultipleMatches(string value)
    {
        await WithNamedChildrenAsync(2, async (name, children) =>
        {
            var (code, stdout, _) = await RunAsync("process", "kill", "--name", name, $"--all-instances={value}");

            Assert.Equal(1, code);
            using var result = JsonDocument.Parse(stdout);
            AssertCandidates(result.RootElement, children);
            Assert.All(children, child => Assert.False(child.HasExited));
        });
    }

    [Theory]
    [InlineData("flase")]
    [InlineData("")]
    [InlineData("2")]
    public async Task Cli_ProcessKill_InvalidAllInstances_RejectsBeforeTermination(string value)
    {
        await WithNamedChildrenAsync(2, async (name, children) =>
        {
            var (code, _, error) = await RunAsync("process", "kill", "--name", name, $"--all-instances={value}");

            Assert.Equal(2, code);
            Assert.Contains("--all-instances", error, StringComparison.Ordinal);
            Assert.All(children, child => Assert.False(child.HasExited));
        });
    }

    [Fact]
    public async Task Cli_ProcessList_ReturnsSuccessJson()
    {
        var (code, stdout, _) = await RunAsync("process", "list", "--limit", "2");

        Assert.Equal(0, code);
        using var doc = JsonDocument.Parse(stdout);
        Assert.True(doc.RootElement.GetProperty("success").GetBoolean(), stdout);
        Assert.True(doc.RootElement.GetProperty("count").GetInt32() <= 2, stdout);
    }

    [Fact]
    public async Task Cli_ProcessKill_ByPid_TerminatesChild()
    {
        var child = StartLongChild();
        try
        {
            var (code, stdout, _) = await RunAsync(
                "process", "kill", "--pid", child.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), "--force");

            Assert.Equal(0, code);
            using var doc = JsonDocument.Parse(stdout);
            Assert.True(doc.RootElement.GetProperty("success").GetBoolean(), stdout);
            Assert.True(child.WaitForExit(5000), "child did not exit after CLI kill");
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
            }
            child.Dispose();
        }
    }

    [Fact]
    public async Task Cli_ProcessKill_WithoutTarget_ReturnsToolError()
    {
        var (code, stdout, _) = await RunAsync("process", "kill");

        Assert.Equal(1, code);
        using var doc = JsonDocument.Parse(stdout);
        Assert.False(doc.RootElement.GetProperty("success").GetBoolean(), stdout);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup; a lingering temp copy is harmless.
        }
    }

    private static void AssertCandidates(JsonElement result, IReadOnlyList<SysProcess> children)
    {
        Assert.False(result.GetProperty("success").GetBoolean());
        Assert.Equal("kill", result.GetProperty("action").GetString());
        Assert.Equal(0, result.GetProperty("count").GetInt32());
        Assert.False(result.TryGetProperty("killed", out _));
        var candidates = result.GetProperty("candidates").EnumerateArray().ToArray();
        Assert.Equal(children.Count, candidates.Length);
        foreach (var child in children)
        {
            var candidate = Assert.Single(candidates, candidate => candidate.GetProperty("pid").GetInt32() == child.Id);
            Assert.Equal(child.ProcessName, candidate.GetProperty("name").GetString(), ignoreCase: true);
            var startTime = candidate.GetProperty("startTime").GetDateTimeOffset();
            Assert.Equal(TimeSpan.Zero, startTime.Offset);
            Assert.Equal(child.StartTime.ToUniversalTime(), startTime.UtcDateTime);
            Assert.Equal(string.Empty, candidate.GetProperty("mainWindowTitle").GetString());
        }
    }

    private static async Task<JsonDocument> KillThroughEntryPointAsync(string route, string name, bool? allInstances)
    {
        if (route == "mcp")
        {
            var services = new ServiceCollection();
            services.AddMcpServer().WithToolsFromAssembly(typeof(ProcessTool).Assembly);
            using var provider = services.BuildServiceProvider();
            var tool = Assert.Single(provider.GetServices<McpServerTool>(), tool => tool.ProtocolTool.Name == "process");
            await using var server = McpServer.Create(
                new StreamServerTransport(Stream.Null, Stream.Null),
                new McpServerOptions { ServerInfo = new() { Name = "process-test", Version = "1.0.0" } },
                serviceProvider: provider);
            var arguments = new Dictionary<string, JsonElement>
            {
                ["action"] = JsonSerializer.SerializeToElement("kill"),
                ["name"] = JsonSerializer.SerializeToElement(name),
                ["force"] = JsonSerializer.SerializeToElement(true),
            };
            if (allInstances.HasValue)
            {
                arguments["allInstances"] = JsonSerializer.SerializeToElement(allInstances.Value);
            }

            var parameters = new CallToolRequestParams { Name = "process", Arguments = arguments };
            var result = await tool.InvokeAsync(new RequestContext<CallToolRequestParams>(
                server, new JsonRpcRequest { Id = new RequestId(1), Method = "tools/call" }, parameters), CancellationToken.None);
            Assert.Equal(allInstances != true, result.IsError);
            return JsonDocument.Parse(Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
        }

        var options = new List<string> { route, "kill", "--name", name, "--force" };
        if (allInstances.HasValue)
        {
            options.Add(allInstances.Value ? "--all-instances" : "--all-instances=false");
        }

        var (code, stdout, stderr) = await RunAsync([.. options]);
        Assert.Equal(allInstances == true ? 0 : 1, code);
        Assert.Equal(string.Empty, stderr);
        return JsonDocument.Parse(stdout);
    }

    private static async Task WithNamedChildrenAsync(
        int count, Func<string, IReadOnlyList<SysProcess>, Task> test)
    {
        var name = $"wincli-proc-test-{Guid.NewGuid():N}";
        var executable = Path.Combine(Path.GetTempPath(), name + ".exe");
        var systemCmd = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
        File.Copy(systemCmd, executable);
        var children = new List<SysProcess>();
        try
        {
            for (var i = 0; i < count; i++)
            {
                var child = SysProcess.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = executable,
                    Arguments = "/d /q /c set /p input=",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                });
                Assert.NotNull(child);
                children.Add(child);
            }

            await test(name, children);
        }
        finally
        {
            foreach (var child in children)
            {
                using (child)
                {
                    if (!child.HasExited)
                    {
                        child.Kill(entireProcessTree: true);
                    }

                    Assert.True(child.WaitForExit(5000), $"Owned child {child.Id} did not exit.");
                }
            }

            File.Delete(executable);
        }
    }

    /// <summary>Runs a CLI command in-process, capturing stdout, stderr, and the exit code.</summary>
    private static async Task<(int Code, string Stdout, string Stderr)> RunAsync(params string[] args)
    {
        using var outWriter = new StringWriter();
        using var errWriter = new StringWriter();
        var parsed = ParsedArgs.Parse(args);
        var code = await CommandDispatcher.DispatchAsync(parsed, outWriter, errWriter, CancellationToken.None);
        return (code, outWriter.ToString(), errWriter.ToString());
    }
}

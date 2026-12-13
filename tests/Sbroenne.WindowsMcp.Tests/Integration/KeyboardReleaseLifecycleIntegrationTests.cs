using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Sbroenne.WindowsMcp.Cli;
using Sbroenne.WindowsMcp.Input;
using Sbroenne.WindowsMcp.Native;

namespace Sbroenne.WindowsMcp.Tests.Integration;

[Collection("KeyboardIntegrationTests")]
public sealed class KeyboardReleaseLifecycleIntegrationTests(KeyboardTestFixture fixture)
    : DesktopInputTestBase
{
    private const string PrimaryKey = "f24";
    private const string SecondaryKey = "f23";

    [SkippableFact]
    public async Task KeyUp_WithInvalidWindowHandle_ReleasesPhysicalKey()
    {
        await EnsurePhysicalKeysReleasedAsync(PrimaryKey);
        using var service = new KeyboardInputService();

        var keyDown = await service.KeyDownAsync(PrimaryKey);
        Assert.True(keyDown.Success, keyDown.Error);
        await AssertPhysicalKeyStateAsync(PrimaryKey, isDown: true);

        var keyUp = await service.KeyUpAsync(PrimaryKey, new nint(-1));

        Assert.True(keyUp.Success, keyUp.Error);
        await AssertPhysicalKeyStateAsync(PrimaryKey, isDown: false);
    }

    [SkippableFact]
    public async Task ReleaseAll_ReleasesEveryPhysicalKey()
    {
        await EnsurePhysicalKeysReleasedAsync(PrimaryKey, SecondaryKey);
        using var service = new KeyboardInputService();

        var firstDown = await service.KeyDownAsync(PrimaryKey);
        var secondDown = await service.KeyDownAsync(SecondaryKey);
        Assert.True(firstDown.Success, firstDown.Error);
        Assert.True(secondDown.Success, secondDown.Error);
        await AssertPhysicalKeyStateAsync(PrimaryKey, isDown: true);
        await AssertPhysicalKeyStateAsync(SecondaryKey, isDown: true);

        var released = await service.ReleaseAllKeysAsync();

        Assert.True(released.Success, released.Error);
        Assert.True(released.HeldKeys is { Count: 0 }, "release_all should report no held keys.");
        await AssertPhysicalKeyStateAsync(PrimaryKey, isDown: false);
        await AssertPhysicalKeyStateAsync(SecondaryKey, isDown: false);
    }

    [SkippableFact]
    public async Task HostStop_ReleasesPhysicalKeyBeforeProcessExit()
    {
        await EnsurePhysicalKeysReleasedAsync(PrimaryKey);
        using var service = new KeyboardInputService();
        using var host = new HostBuilder()
            .ConfigureServices(services => services.AddSingleton<IHostedService>(
                new KeyboardInputCleanupHostedService(() => service)))
            .Build();
        await host.StartAsync();

        var keyDown = await service.KeyDownAsync(PrimaryKey);
        Assert.True(keyDown.Success, keyDown.Error);
        await AssertPhysicalKeyStateAsync(PrimaryKey, isDown: true);

        await host.StopAsync();

        await AssertPhysicalKeyStateAsync(PrimaryKey, isDown: false);
    }

    [SkippableFact]
    public async Task Dispose_ReleasesPhysicalKey()
    {
        await EnsurePhysicalKeysReleasedAsync(PrimaryKey);
        var service = new KeyboardInputService();

        try
        {
            var keyDown = await service.KeyDownAsync(PrimaryKey);
            Assert.True(keyDown.Success, keyDown.Error);
            await AssertPhysicalKeyStateAsync(PrimaryKey, isDown: true);

            service.Dispose();

            await AssertPhysicalKeyStateAsync(PrimaryKey, isDown: false);
        }
        finally
        {
            service.Dispose();
            await EnsurePhysicalKeysReleasedAsync(PrimaryKey);
        }
    }

    [SkippableFact]
    public async Task CliServiceStop_ReleasesPhysicalKey()
    {
        await EnsurePhysicalKeysReleasedAsync(PrimaryKey);

        var started = await RunCliAsync("service", "start");
        Assert.True(started.Code == 0, started.Error + started.Output);

        try
        {
            var keyDown = await RunCliAsync("keyboard", "key_down", "--window",
                fixture.TestWindowHandle.ToString(CultureInfo.InvariantCulture), "--key", PrimaryKey);
            Assert.True(keyDown.Code == 0, keyDown.Error + keyDown.Output);
            await AssertPhysicalKeyStateAsync(PrimaryKey, isDown: true);

            var stopped = await RunCliAsync("service", "stop");
            Assert.True(stopped.Code == 0, stopped.Error + stopped.Output);
            await AssertPhysicalKeyStateAsync(PrimaryKey, isDown: false);
        }
        finally
        {
            await RunCliAsync("service", "stop");
            await EnsurePhysicalKeysReleasedAsync(PrimaryKey);
        }
    }

    [SkippableFact]
    public async Task McpStdioDisconnect_ReleasesPhysicalKey()
    {
        await EnsurePhysicalKeysReleasedAsync(PrimaryKey);

        var server = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            }
        };
        server.StartInfo.ArgumentList.Add(typeof(KeyboardInputService).Assembly.Location);
        server.StartInfo.Environment.Remove("WINDOWS_MCP_TOOLS");
        server.StartInfo.Environment.Remove("WINDOWS_MCP_EXCLUDE_TOOLS");
        Assert.True(server.Start(), "Could not start the MCP server process.");
        var standardError = server.StandardError.ReadToEndAsync();

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await SendJsonRpcAsync(server, 1, "initialize", new
            {
                protocolVersion = "2024-11-05",
                capabilities = new { },
                clientInfo = new { name = "keyboard-lifecycle-test", version = "1.0" }
            }, timeout.Token);
            var initialized = await ReadJsonRpcResponseAsync(server, 1, timeout.Token);
            Assert.True(initialized.TryGetProperty("result", out _), "MCP server did not initialize.");

            await SendNotificationAsync(server, "notifications/initialized", new { }, timeout.Token);
            await SendJsonRpcAsync(server, 2, "tools/call", new
            {
                name = "keyboard_control",
                arguments = new
                {
                    windowHandle = fixture.TestWindowHandle.ToString(CultureInfo.InvariantCulture),
                    action = "key_down",
                    key = PrimaryKey
                }
            }, timeout.Token);
            var response = await ReadJsonRpcResponseAsync(server, 2, timeout.Token);
            var content = response.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString();
            Assert.NotNull(content);
            using (var result = JsonDocument.Parse(content))
            {
                Assert.True(result.RootElement.GetProperty("success").GetBoolean(), content);
            }

            await AssertPhysicalKeyStateAsync(PrimaryKey, isDown: true);
            server.StandardInput.Close();
            await server.WaitForExitAsync(timeout.Token);
            Assert.True(server.ExitCode == 0, await standardError);
            await AssertPhysicalKeyStateAsync(PrimaryKey, isDown: false);
        }
        finally
        {
            if (!server.HasExited)
            {
                server.Kill(entireProcessTree: true);
                await server.WaitForExitAsync();
            }

            await EnsurePhysicalKeysReleasedAsync(PrimaryKey);
            server.Dispose();
        }
    }

    [SkippableFact]
    public async Task ProcessExit_ReleasesPhysicalKey()
    {
        await EnsurePhysicalKeysReleasedAsync(PrimaryKey);
        var fixturePath = Path.Combine(AppContext.BaseDirectory, "Sbroenne.WindowsMcp.Cli.TestFixture.exe");
        using var process = Process.Start(new ProcessStartInfo(fixturePath)
        {
            ArgumentList = { "--hold-key-and-exit", PrimaryKey },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        }) ?? throw new InvalidOperationException("Could not start the keyboard exit fixture.");

        try
        {
            var marker = await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal("held", marker);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            var standardError = await process.StandardError.ReadToEndAsync();
            Assert.True(process.ExitCode == 0, standardError);
            await AssertPhysicalKeyStateAsync(PrimaryKey, isDown: false);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }

            await EnsurePhysicalKeysReleasedAsync(PrimaryKey);
        }
    }

    private static async Task SendJsonRpcAsync(
        Process process,
        int id,
        string method,
        object parameters,
        CancellationToken cancellationToken)
    {
        await SendNotificationAsync(process, method, parameters, cancellationToken, id);
    }

    private static async Task SendNotificationAsync(
        Process process,
        string method,
        object parameters,
        CancellationToken cancellationToken,
        int? id = null)
    {
        var payload = id.HasValue
            ? JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id,
                method,
                @params = parameters
            })
            : JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                method,
                @params = parameters
            });
        await process.StandardInput.WriteLineAsync(payload.AsMemory(), cancellationToken);
        await process.StandardInput.FlushAsync(cancellationToken);
    }

    private static async Task<JsonElement> ReadJsonRpcResponseAsync(
        Process process,
        int id,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            var line = await process.StandardOutput.ReadLineAsync(cancellationToken);
            Assert.NotNull(line);
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            using var document = JsonDocument.Parse(line);
            if (document.RootElement.TryGetProperty("id", out var responseId) &&
                responseId.GetInt32() == id)
            {
                return document.RootElement.Clone();
            }
        }
    }

    private static async Task AssertPhysicalKeyStateAsync(string key, bool isDown)
    {
        Assert.True(VirtualKeyMapper.TryGetVirtualKeyCode(key, out var virtualKeyCode));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        while (IsPhysicalKeyDown(virtualKeyCode) != isDown)
        {
            await Task.Delay(20, timeout.Token);
        }
    }

    private static bool IsPhysicalKeyDown(int virtualKeyCode) =>
        (NativeMethods.GetAsyncKeyState(virtualKeyCode) & 0x8000) != 0;

    private async Task EnsurePhysicalKeysReleasedAsync(params string[] keys)
    {
        fixture.EnsureTestWindowFocused();
        using var service = new KeyboardInputService();
        foreach (var key in keys)
        {
            var keyDown = await service.KeyDownAsync(key);
            Assert.True(keyDown.Success, keyDown.Error);
        }

        var release = await service.ReleaseAllKeysAsync();
        Assert.True(release.Success, release.Error);
        foreach (var key in keys)
        {
            await AssertPhysicalKeyStateAsync(key, isDown: false);
        }
    }

    private static async Task<(int Code, string Output, string Error)> RunCliAsync(params string[] arguments)
    {
        var info = new ProcessStartInfo(Path.ChangeExtension(typeof(CommandDispatcher).Assembly.Location, ".exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info) ??
            throw new InvalidOperationException("Could not start the CLI process.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(45));
        await Task.WhenAll(output, error).WaitAsync(TimeSpan.FromSeconds(10));
        return (process.ExitCode, await output, await error);
    }
}

using Microsoft.Extensions.Hosting;

namespace Sbroenne.WindowsMcp.Input;

internal sealed class KeyboardInputCleanupHostedService(
    Func<KeyboardInputService> getKeyboardInputService) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        var result = await getKeyboardInputService().ReleaseAllKeysAsync(CancellationToken.None);
        if (!result.Success)
        {
            var message = $"Failed to release held keys during MCP shutdown: {result.Error}";
            Console.Error.WriteLine(message);
            throw new InvalidOperationException(message);
        }
    }
}

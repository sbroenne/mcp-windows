using Microsoft.Extensions.Logging;
using Sbroenne.WindowsMcp.Automation;

namespace Sbroenne.WindowsMcp.Tests.Integration;

public sealed class WindowAutomationIdReadTests
{
    [Fact]
    public async Task MissingWindow_LogsReadFailureAndReturnsNoId()
    {
        using var thread = new UIAutomationThread();
        var logger = new RecordingLogger();
        using var service = new UIAutomationService(thread, new(), new(), new(), null, new(), logger);

        var result = await service.GetWindowAutomationIdAsync(new nint(-100), CancellationToken.None);

        Assert.Null(result);
        Assert.Contains(LogLevel.Warning, logger.Levels);
    }

    [Fact]
    public async Task CanceledRead_PropagatesCancellation()
    {
        using var thread = new UIAutomationThread();
        using var service = new UIAutomationService(thread, new(), new(), new(), null, new(), new RecordingLogger());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.GetWindowAutomationIdAsync(new nint(-100), cancellation.Token));
    }

    [Fact]
    public async Task UnavailableAutomationThread_DoesNotHideInfrastructureFailure()
    {
        using var thread = new UIAutomationThread();
        using var service = new UIAutomationService(thread, new(), new(), new(), null, new(), new RecordingLogger());
        thread.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            service.GetWindowAutomationIdAsync(new nint(-100), CancellationToken.None));
    }

    private sealed class RecordingLogger : ILogger<UIAutomationService>
    {
        public List<LogLevel> Levels { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Levels.Add(logLevel);
    }
}

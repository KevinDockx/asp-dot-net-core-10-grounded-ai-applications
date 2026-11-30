using Microsoft.Extensions.Logging;

namespace Morrowfield.Evaluation.Diagnostics;

/// <summary>
/// Writes each log entry as one line, straight to the console, on the thread that logged it.
/// </summary>
/// <remarks>
/// The default console logger writes from a background queue, so its lines can land anywhere in
/// the probe's own output. Writing synchronously keeps every log line exactly where it was logged.
/// The category name is left out to keep each line short enough to read in a terminal.
/// </remarks>
internal sealed class SingleLineConsoleLoggerProvider : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new SingleLineConsoleLogger();

    public void Dispose()
    {
    }

    private sealed class SingleLineConsoleLogger : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                Console.WriteLine($"{Abbreviate(logLevel)}: {formatter(state, exception)}");
            }
        }

        private static string Abbreviate(LogLevel logLevel) => logLevel switch
        {
            LogLevel.Trace => "trce",
            LogLevel.Debug => "dbug",
            LogLevel.Information => "info",
            LogLevel.Warning => "warn",
            LogLevel.Error => "fail",
            _ => "crit"
        };
    }
}
using Microsoft.Extensions.Logging;

namespace AndroidXYD.ApplicationCore.Logging;

public sealed class TerminalLogRelay
{
    public event Action<string>? LogReceived;

    public void Publish(LogLevel level, string category, string message)
    {
        var shortCat = category.Split('.').LastOrDefault() ?? category;
        LogReceived?.Invoke($"[App:{level}] {shortCat}: {message}");
    }
}

public sealed class RelayLoggerProvider : ILoggerProvider
{
    private readonly TerminalLogRelay _relay;

    public RelayLoggerProvider(TerminalLogRelay relay)
    {
        _relay = relay;
    }

    public ILogger CreateLogger(string categoryName) => new RelayLogger(categoryName, _relay);
    public void Dispose() { }

    private sealed class RelayLogger : ILogger
    {
        private readonly string _category;
        private readonly TerminalLogRelay _relay;

        public RelayLogger(string category, TerminalLogRelay relay)
        {
            _category = category;
            _relay = relay;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var msg = formatter(state, exception);
            if (exception is not null) msg += $" ({exception.Message})";
            _relay.Publish(logLevel, _category, msg);
        }
    }
}

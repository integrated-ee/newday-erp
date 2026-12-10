using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Spike.Tests;

/// <summary>
/// Captures what Npgsql logs at debug level for commands and transactions (BEGIN, COMMIT, ROLLBACK),
/// tagged with the physical connection (connector) it ran on.
/// </summary>
internal sealed class SqlCapture : ILoggerProvider, ILogger
{
    public ConcurrentQueue<(int Backend, string Message)> Commands { get; } = new();

    public void Attach(NpgsqlDataSourceBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.UseLoggerFactory(LoggerFactory.Create(b => b.AddProvider(this).SetMinimumLevel(LogLevel.Trace)));
    }

    public ILogger CreateLogger(string categoryName) => categoryName is "Npgsql.Command" or "Npgsql.Transaction" ? this : NullLogger;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        var backend = state is IReadOnlyList<KeyValuePair<string, object?>> fields
            && fields.FirstOrDefault(f => f.Key == "ConnectorId").Value is int id ? id : -1;
        Commands.Enqueue((backend, formatter(state, exception)));
    }

    public bool IsEnabled(LogLevel logLevel) => true;
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public void Dispose() { }

    private static readonly ILogger NullLogger = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
}

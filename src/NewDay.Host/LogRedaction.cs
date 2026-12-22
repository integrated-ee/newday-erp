using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NewDay.ServiceDefaults;

namespace NewDay.Host;

/// <summary>
/// Keeps invite link keys and search text out of every log (#264, spec <c>docs/specs/platform-hooks-invites.md</c> Q17 and open
/// question 16). ASP.NET Core's request logs write the full URL, query string included, and an invite link carries
/// its key there (<c>/account/invitation?…&amp;key=…</c>). The host's logger factory is wrapped so every message and
/// every structured value has the value of a <c>key</c> query parameter (plain or URL-encoded) replaced by
/// <see cref="Mask"/> before any provider sees it, at every level and category, whatever filters a provider sets. The
/// value of a <c>q</c> parameter is masked the same way (<see cref="SearchTextRedaction"/>, docs/specs/global-search.md
/// GS46): it can be a person's name or personal code.
/// </summary>
internal static partial class LogRedaction
{
    /// <summary>What a redacted value is replaced with.</summary>
    internal const string Mask = "***";

    /// <summary>Replaces the host's <see cref="ILoggerFactory"/> with one whose loggers redact link keys.</summary>
    internal static void AddLogRedaction(this IServiceCollection services) =>
        services.Replace(ServiceDescriptor.Singleton<ILoggerFactory>(provider => new RedactingLoggerFactory(new LoggerFactory(
            provider.GetServices<ILoggerProvider>(),
            provider.GetRequiredService<IOptionsMonitor<LoggerFilterOptions>>(),
            provider.GetService<IOptions<LoggerFactoryOptions>>(),
            provider.GetService<IExternalScopeProvider>()))));

    /// <summary>
    /// Fails start-up when the resolved <see cref="ILoggerFactory"/> is not the redacting one: a later replacement
    /// (another logging library, a module's services) would otherwise drop the redaction silently.
    /// </summary>
    /// <exception cref="InvalidOperationException">Another logger factory replaced the host's.</exception>
    internal static void EnsureActive(IServiceProvider services)
    {
        var factory = services.GetRequiredService<ILoggerFactory>();
        if (factory is not RedactingLoggerFactory)
        {
            throw new InvalidOperationException(
                $"The logger factory is {factory.GetType().FullName}, not the host's redacting one: something registered its own ILoggerFactory after "
                + "NewDayHost.CreateBuilder, and invite link keys and search text would reach the logs. Add logging providers (ILoggerProvider) instead of replacing the factory.");
        }
    }

    /// <summary>The text with the value of every <c>key</c> and <c>q</c> query parameter masked; the same instance when there is none.</summary>
    internal static string Redact(string text) =>
        SearchTextRedaction.Redact(text.Contains("key", StringComparison.OrdinalIgnoreCase) ? KeyParameter().Replace(text, Mask) : text);

    /// <summary>
    /// The value of a <c>key</c> query parameter: after <c>?key=</c> or <c>&amp;key=</c>, or their URL-encoded forms
    /// (a return URL that carries the link), up to the next separator.
    /// </summary>
    [GeneratedRegex(@"(?<=(?:[?&]|%3F|%26)key(?:=|%3D))[^&\s#""']+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KeyParameter();

    internal sealed class RedactingLoggerFactory(ILoggerFactory inner) : ILoggerFactory
    {
        public ILogger CreateLogger(string categoryName) => new RedactingLogger(inner.CreateLogger(categoryName));

        public void AddProvider(ILoggerProvider provider) => inner.AddProvider(provider);

        public void Dispose() => inner.Dispose();
    }

    private sealed class RedactingLogger(ILogger inner) : ILogger
    {
        public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(logLevel);

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull =>
            Redacted(state, state.ToString() ?? "") is { } redacted ? inner.BeginScope(redacted) : inner.BeginScope(state);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!inner.IsEnabled(logLevel))
            {
                return;
            }

            // An exception can carry the URL too (e.g. Kestrel's BadHttpRequestException names the request target).
            var safe = RedactedException.Of(exception);
            if (Redacted(state, formatter(state, safe)) is { } redacted)
            {
                inner.Log(logLevel, eventId, redacted, safe, static (s, _) => s.Message);
            }
            else
            {
                inner.Log(logLevel, eventId, state, safe, formatter);
            }
        }

        /// <summary>The state with its message and values redacted, or null when nothing in it carries a key.</summary>
        private static RedactedState? Redacted<TState>(TState state, string message)
        {
            var values = state as IEnumerable<KeyValuePair<string, object?>>;
            var redactedMessage = Redact(message);
            if (ReferenceEquals(redactedMessage, message) && (values is null || !values.Any(v => v.Value is string or Uri && Redact(Text(v.Value)) != Text(v.Value))))
            {
                return null;
            }

            // Every value becomes redacted text: a provider that writes values separately sees no key either.
            return new RedactedState(
                redactedMessage,
                [.. (values ?? []).Select(v => new KeyValuePair<string, object?>(v.Key, v.Value is null ? null : Redact(Text(v.Value))))]);
        }

        private static string Text(object? value) => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
    }

    /// <summary>
    /// An exception whose text carried a key: its message and <see cref="ToString"/> (type, message, stack trace and inner
    /// exceptions, as the original wrote them) with the key masked. The original is not kept as the inner exception, since a
    /// provider that walks inner exceptions would print it.
    /// </summary>
    internal sealed class RedactedException : Exception
    {
        private readonly string _text;

        private RedactedException(string message, string text, int hResult)
            : base(message)
        {
            _text = text;
            HResult = hResult;
        }

        /// <summary>The exception itself when its text carries no key, otherwise a redacted copy; null for null.</summary>
        public static Exception? Of(Exception? exception)
        {
            if (exception is null)
            {
                return null;
            }

            var text = exception.ToString();
            var redacted = Redact(text);
            return ReferenceEquals(redacted, text) ? exception : new RedactedException(Redact(exception.Message), redacted, exception.HResult);
        }

        /// <inheritdoc />
        public override string ToString() => _text;
    }

    /// <summary>A log state after redaction: the message and the structured values, as text.</summary>
    private sealed class RedactedState(string message, IReadOnlyList<KeyValuePair<string, object?>> values) : IReadOnlyList<KeyValuePair<string, object?>>
    {
        public string Message { get; } = message;

        public int Count => values.Count;

        public KeyValuePair<string, object?> this[int index] => values[index];

        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => values.GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

        public override string ToString() => Message;
    }
}

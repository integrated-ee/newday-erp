using System.Data.Common;
using System.Text.RegularExpressions;

namespace NewDay.Kernel;

/// <summary>
/// Tells a fault of the platform from a fault of the hook that met it. Whoever guards a hook (the plugin host, the rule
/// engine, the figures of a policy, the search for a person, the look-up of a source) lets these through untouched, so they are retried and reported like
/// everywhere else and nobody is told to repair a module that did nothing wrong (docs/specs/wasm-plugin-host.md WPH46, #1026;
/// docs/specs/rule-bindings.md RB46, #1044; docs/specs/policy-order-totals.md POT64, #1049;
/// docs/specs/provenance-and-activity-log.md PV108, #1062).
/// </summary>
public static class PlatformFaults
{
    /// <summary>
    /// True for the kernel's own signals (<see cref="StreamNotLoadedException"/>, <see cref="PlanFootprintExceededException"/>,
    /// a cancellation), a database that fails or does not answer in time, and a lost key. A
    /// <see cref="RegexMatchTimeoutException"/> is none: it speaks of a text and its pattern, not of the platform.
    /// </summary>
    /// <param name="exception">What came out of the hook or its read.</param>
    public static bool Is(Exception exception) =>
        exception is not RegexMatchTimeoutException
        && exception is StreamNotLoadedException or PlanFootprintExceededException or OperationCanceledException or DbException or TimeoutException or PersonalDataKeyMissingException;
}

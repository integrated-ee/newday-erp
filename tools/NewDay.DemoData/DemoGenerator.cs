namespace NewDay.DemoData;

/// <summary>The engine (docs/specs/demo-data.md 1.2, 2, 7).</summary>
public static class DemoGenerator
{
    /// <summary>
    /// Generates: guard and preflight, then every plan in engine order, then <see cref="VerifyAsync"/>. Never throws for a
    /// refusal, a failure or a cancellation: the report says which (<see cref="DemoRunReport.Status"/>,
    /// <see cref="DemoRunReport.Error"/>).
    /// </summary>
    /// <param name="options">The options.</param>
    /// <param name="target">The target.</param>
    /// <param name="settings">The system clock and an optional interceptor; null for the defaults.</param>
    /// <param name="cancellationToken">Checked before every plan; a sent plan is committed or not, never half.</param>
    public static Task<DemoRunReport> GenerateAsync(DemoOptions options, DemoTarget target, DemoRunSettings? settings = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(target);
        return new DemoEngine(options, target, settings ?? new DemoRunSettings(), cancellationToken).RunAsync();
    }

    /// <summary>Runs the checks V1–V10 and the smoke list of section 7 against the target.</summary>
    /// <param name="options">The options of the run to verify.</param>
    /// <param name="target">The target.</param>
    /// <param name="settings">The system clock; null for the defaults.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public static Task<DemoVerifyReport> VerifyAsync(DemoOptions options, DemoTarget target, DemoRunSettings? settings = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(target);
        return VerifyCoreAsync(options, target, settings ?? new DemoRunSettings(), cancellationToken);
    }

    private static async Task<DemoVerifyReport> VerifyCoreAsync(DemoOptions options, DemoTarget target, DemoRunSettings settings, CancellationToken cancellationToken)
    {
        var run = new DemoRun(options, options.Today ?? DemoEngine.SystemDate(settings));

        // On a local target not yet prepared, verify runs the guard of 1.3 first, as generate does.
        if (target is LocalTarget { Prepared: false } local && await local.PrepareAsync(run, settings, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return new DemoVerifyReport([new DemoCheckResult("target", false, [$"{refused.Code}: {refused.Message}"])]);
        }

        return await DemoVerifier.VerifyAsync(run, target, settings.OnReplayRead, cancellationToken).ConfigureAwait(false);
    }
}

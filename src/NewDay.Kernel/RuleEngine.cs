using System.Diagnostics;
using System.Globalization;

namespace NewDay.Kernel;

/// <summary>
/// What a read-side rule session (<see cref="ReadSideRules"/>) adds to the steps of a rule ask: the bindings it loaded,
/// the discovery pass and which provider asked for a stream (docs/specs/rule-bindings.md §3).
/// </summary>
internal interface IRuleSessionHooks
{
    /// <summary>True during a discovery pass: steps whose prefetched streams are not all loaded are not run.</summary>
    bool Discovery { get; }

    /// <summary>The provider the company's binding of <paramref name="slot"/> names, or null for none; may throw <see cref="StreamNotLoadedException"/>.</summary>
    string? Binding(string slot);

    /// <summary>Collects a step's prefetched streams; true when all are loaded.</summary>
    bool Prefetch(IReadOnlyList<StreamId> streams, string slot, string provider);

    /// <summary>A step of <paramref name="provider"/> on <paramref name="slot"/> read a stream not loaded yet.</summary>
    void Missing(StreamId stream, string slot, string provider);
}

/// <summary>
/// <c>reads.Provide</c> on a decision rule (docs/specs/rule-bindings.md §2, decisions 6, 7, 11 and 13): the company check,
/// the built-in rule, the ordinary refinements, the bound provider and the statutory refinements, each step's result
/// checked. The same code on the command side and the read side. Refusals are <see cref="RuleRefusedException"/>s; the
/// exceptions of decision 11 pass through every step untouched.
/// </summary>
internal static class RuleEngine
{
    private static string SetCommand => ContractNameAttribute.Of(typeof(SetRuleBinding))!;

    /// <summary>The rule's answer.</summary>
    /// <param name="rule">The rule's steps.</param>
    /// <param name="slot">The slot.</param>
    /// <param name="request">The request; names its company.</param>
    /// <param name="reads">The read context the providers read through.</param>
    /// <param name="binding">Reads the bound provider's name (null or <c>built-in</c> for the built-in rule).</param>
    /// <param name="hooks">The read-side session, or null on the command side.</param>
    public static TResult Provide<TRequest, TResult>(
        RuleSteps rule, ProviderSlot<TRequest, TResult> slot, TRequest request, IReadContext reads, Func<string?> binding, IRuleSessionHooks? hooks)
    {
        var context = reads.Context;
        var tenantWide = context.Company.Value == Guid.Empty;
        if (!tenantWide && request is IRuleRequest asked && asked.Company != context.Company)
        {
            // Decision 13: no binding of another company is ever read.
            var company = asked.Company.Value.ToString("D", CultureInfo.InvariantCulture);
            throw new RuleRefusedException(new TypedError(
                KernelErrorCodes.RuleCompanyMismatch,
                $"The rule {rule.Title} ({rule.Slot}) was asked for company {company}, not the context's company; a rule answers only for its own company.",
                rule: "rule-own-company",
                args: Args(rule.Slot, ("company", company))));
        }

        // The binding is read first, so it is in what decided even when an earlier step refuses (RB103); it is used after
        // the ordinary refinements (decision 6). A tenant-wide ask reads none.
        var bound = tenantWide ? null : binding();
        var result = slot.Initial(request);
        foreach (var (module, provider) in rule.Ordinary)
        {
            if (!Step(rule, slot, request, reads, hooks, module, provider, ref result))
            {
                return result;
            }
        }

        if (bound is not null && !string.Equals(bound, RuleBindings.BuiltIn, StringComparison.Ordinal))
        {
            if (!rule.Named.TryGetValue(bound, out var named))
            {
                throw new RuleRefusedException(new TypedError(
                    KernelErrorCodes.RuleProviderMissing,
                    $"The company's rule {rule.Title} ({rule.Slot}) is answered by {bound}, which is not installed. Choose another provider or the built-in rule.",
                    rule: "bound-provider-installed",
                    suggestion: new SuggestedCommand(SetCommand, $"Bind {rule.Slot} to an installed provider or to {RuleBindings.BuiltIn}."),
                    args: Args(rule.Slot, ("provider", bound))));
            }

            if (!Step(rule, slot, request, reads, hooks, bound, named.Provider, ref result))
            {
                return result;
            }
        }

        foreach (var (module, provider) in rule.Statutory)
        {
            if (!Step(rule, slot, request, reads, hooks, module, provider, ref result))
            {
                return result;
            }
        }

        return result;
    }

    /// <summary>
    /// True for the exceptions that pass through a provider step untouched (decision 11): the faults of the platform
    /// (<see cref="PlatformFaults"/>, #1044), the plan footprint abort included (docs/specs/slice-4/period-close.md
    /// decision 17), and the refusals the kernel raises itself.
    /// </summary>
    internal static bool PassesThrough(Exception e) =>
        PlatformFaults.Is(e) || e is MissingProviderException or RuleRefusedException;

    /// <summary>
    /// Runs one provider step and checks its result. False in a discovery pass when the step cannot run yet (its streams
    /// are not loaded, or it would refuse): the answer is then the result before it. Everything the step's code runs (the
    /// prefetch, the provider and the slot's check) is guarded: an exception other than those of decision 11 refuses
    /// the command rather than crashing it.
    /// </summary>
    private static bool Step<TRequest, TResult>(
        RuleSteps rule, ProviderSlot<TRequest, TResult> slot, TRequest request, IReadContext reads, IRuleSessionHooks? hooks, string name, object provider, ref TResult result)
    {
        var discovery = hooks?.Discovery == true;
        if (discovery && provider is IRulePrefetch<TRequest> prefetch)
        {
            IReadOnlyList<StreamId> streams;
            try
            {
                streams = prefetch.Prefetch(request);
            }
            catch (Exception e) when (!PassesThrough(e))
            {
                // A prefetch reads nothing, so it never waits for a stream: one that throws refuses the read (RBE16).
                throw Failed(rule, name, e);
            }

            if (!hooks!.Prefetch(streams, rule.Slot, name))
            {
                return false;
            }
        }

        TResult next;
        try
        {
            next = ((IChainedProvider<TRequest, TResult>)provider).Provide(request, result, reads);
        }
        catch (StreamNotLoadedException missing)
        {
            hooks?.Missing(missing.Stream, rule.Slot, name);
            if (discovery)
            {
                return false;
            }

            throw;
        }
        catch (RuleRefusedException) when (discovery)
        {
            return false;
        }
        catch (HookRefusedException e)
        {
            // A sandboxed rule provider (e.g. Wasm plugin, #35) refused with a typed plugin.* error:
            // suppress during discovery (like RuleRefusedException) and surface as RuleRefusedException so
            // both command-side PlanRunner and read-side rule sessions (e.g. PlanningReads) handle it uniformly.
            return discovery ? false : throw new RuleRefusedException(e.Error);
        }
        catch (Exception e) when (!PassesThrough(e))
        {
            return discovery ? false : throw Failed(rule, name, e);
        }

        if (next is null)
        {
            // A rule's result is a record (decision 17): null is no answer.
            return discovery ? false : throw Failed(rule, name, null);
        }

        string? problem;
        try
        {
            problem = slot.Check(request, next);
        }
        catch (Exception e) when (!PassesThrough(e))
        {
            Publish(e);
            // The exception's text stays out of the refusal (RBE8).
            problem = "The rule's check could not judge it.";
        }

        if (problem is not null)
        {
            if (discovery)
            {
                return false;
            }

            throw new RuleRefusedException(new TypedError(
                KernelErrorCodes.RuleResultInvalid,
                $"The company's rule {rule.Title} ({rule.Slot}) got an answer from {name} that is not valid: {problem} Choose another provider or the built-in rule.",
                rule: "rule-result-valid",
                suggestion: new SuggestedCommand(SetCommand, $"Bind {rule.Slot} to another provider or to {RuleBindings.BuiltIn}."),
                args: Args(rule.Slot, ("provider", name), ("problem", problem))));
        }

        result = next;
        return true;
    }

    /// <summary><c>kernel.rule-provider-failed</c> for a step that threw <paramref name="e"/> or answered null.</summary>
    private static RuleRefusedException Failed(RuleSteps rule, string name, Exception? e)
    {
        if (e is not null)
        {
            Publish(e);
        }

        // The exception's text stays out of the refusal (RBE8): it may hold a provider's internals.
        var what = e is null ? "gave no answer" : $"failed ({e.GetType().Name})";
        return new RuleRefusedException(new TypedError(
            KernelErrorCodes.RuleProviderFailed,
            $"The company's rule {rule.Title} ({rule.Slot}) could not be answered: {name} {what}. Choose another provider or the built-in rule.",
            rule: "provider-total",
            suggestion: new SuggestedCommand(SetCommand, $"Bind {rule.Slot} to another provider or to {RuleBindings.BuiltIn}."),
            args: Args(rule.Slot, ("provider", name))));
    }

    /// <summary>
    /// RB43: the exception is recorded on the current trace (the request's activity, exported by the host's telemetry),
    /// never in the refusal. Recording changes no decision, so the step stays pure.
    /// </summary>
    private static void Publish(Exception e) => Activity.Current?.AddException(e);

    internal static Dictionary<string, string> Args(string slot, params (string Key, string Value)[] more)
    {
        var args = new Dictionary<string, string>(StringComparer.Ordinal) { ["slot"] = slot };
        foreach (var (key, value) in more)
        {
            args[key] = value;
        }

        return args;
    }
}

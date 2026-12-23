using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;

namespace NewDay.Architecture.Tests;

/// <summary>
/// Spec <c>docs/specs/tenancy.md</c> TN10–TN13 (#449). <see cref="PostgresKernel"/> is written for one database per
/// tenant: several of its reads and lookups take a tenant and ignore it. That is safe only while the host serves one
/// tenant per kernel database (TN1–TN9), until tenant routing (#266). This audit lists every such method; a new kernel
/// read that ignores the tenant fails here until someone adds it to <see cref="IgnoresTenant"/> on purpose, with a reason.
/// </summary>
/// <remarks>
/// <para>PUBLIC_SURFACE assumed: none beyond today's <see cref="PostgresKernel"/>, <see cref="TenantId"/>,
/// <see cref="CommandContext"/> and <see cref="KernelIdempotency"/>.</para>
/// <para>
/// Scope: every awaitable public instance method of <see cref="PostgresKernel"/> (all partial files) and every
/// interface member it implements explicitly, except <c>DisposeAsync</c>. A method "uses the tenant" when it has a
/// <see cref="TenantId"/> or <see cref="CommandContext"/> parameter and its IL loads that parameter (for an async
/// method: its state machine's <c>MoveNext</c> loads the hoisted field). A method without such a parameter cannot
/// use a tenant and must be on the list. For a <see cref="CommandContext"/> the check is only that the context flows
/// on; that its tenant reaches the idempotency lookup is pinned by TN13 on the fingerprints.
/// </para>
/// <para>
/// Limit: the audit proves only that the tenant parameter is used, not that the method's SQL filters by it. Methods
/// known to use the tenant without filtering (for a keyring, a context) are listed by hand in
/// <see cref="UsesTenantWithoutFiltering"/>.
/// </para>
/// </remarks>
public sealed class KernelTenantReadAuditTests
{
    private const string OneTenant =
        "One kernel database serves one tenant until tenant routing (#266); the host refuses a second tenant outside Development and Testing (#449).";

    private const string WholeDatabase =
        "Reads or rebuilds the whole kernel database and takes no tenant; one kernel database is one tenant until #266 (#449).";

    /// <summary>
    /// The kernel methods that ignore the tenant today, by signature, each with the reason it is safe. Changing this list
    /// is a security decision: a method leaves it when it filters by tenant (or #266 routes per tenant), and joins it
    /// only with a reviewed reason.
    /// </summary>
    private static readonly Dictionary<string, string> IgnoresTenant = new(StringComparer.Ordinal)
    {
        // From the audit's own output on main at 3a6d92f (TN10).
        // Take a tenant and ignore it (reads, and FindAuditAsync / FindEventsAsync, the lookups by command id).
        ["FindAuditAsync(TenantId, IReadOnlyCollection<Guid>, CancellationToken)"] = OneTenant,
        ["FindEntriesAsync(TenantId, CompanyId, EntryQuery, Int32, Nullable<Int64>, CancellationToken)"] = OneTenant,
        ["FindEntriesNewestFirstAsync(TenantId, CompanyId, EntryQuery, Int32, Nullable<Int64>, CancellationToken)"] = OneTenant,
        ["FindEventsAsync(TenantId, IReadOnlyCollection<Guid>, CancellationToken)"] = OneTenant,
        ["FindJournalLinesAsync(TenantId, CompanyId, JournalLineQuery, JournalLineOrder, Int32, JournalLineCursor, CancellationToken)"] = OneTenant,
        ["FindRecordStreamsAsync(TenantId, IReadOnlyCollection<RecordStreamQuery>, IReadOnlyCollection<String>, CancellationToken)"] = OneTenant,
        ["GetStateAsync(TenantId, StreamId, CancellationToken)"] = OneTenant,
        ["JournalPositionAsync(TenantId, CompanyId, Nullable<DateTimeOffset>, CancellationToken)"] = OneTenant,
        ["LastNumberAsync(TenantId, CompanyId, String, CancellationToken)"] = OneTenant,
        ["ListIndexAsync(TenantId, ListIndexRead, CancellationToken)"] = OneTenant,
        ["ListStatesAsync(TenantId, String, String, String, Int32, CancellationToken)"] = OneTenant,
        ["ReadJournalBatchAsync(TenantId, CompanyId, JournalReadBatch, CancellationToken)"] = OneTenant,
        ["ReadLatestRecordVersionAsync(TenantId, StreamId, CancellationToken)"] = OneTenant,
        ["ReadPeriodBalancesAsync(TenantId, CompanyId, PeriodBalanceQuery, CancellationToken)"] = OneTenant,
        ["ReadRecordVersionsAsync(TenantId, StreamId, CancellationToken)"] = OneTenant,
        ["SummarizeStockBalancesAsync(TenantId, CompanyId, String, CancellationToken)"] = OneTenant, // inventory A1 (#140)
        ["ReadStreamAsync(TenantId, StreamId, CancellationToken)"] = OneTenant,
        ["ReadStreamsAsync(TenantId, IReadOnlyCollection<StreamId>, CancellationToken)"] = OneTenant,
        ["SummarizeAccountBalancesAsync(TenantId, CompanyId, IReadOnlyCollection<String>, Nullable<DateOnly>, CancellationToken)"] = OneTenant,
        ["SummarizeCostObjectBalancesAsync(TenantId, CompanyId, IReadOnlyCollection<String>, CancellationToken)"] = OneTenant,
        ["SummarizeEntriesAsync(TenantId, CompanyId, EntryQuery, CancellationToken)"] = OneTenant,
        ["SummarizeJournalAsync(TenantId, CompanyId, JournalLineQuery, CancellationToken)"] = OneTenant,
        ["SummarizePartyBalancesAsync(TenantId, CompanyId, IReadOnlyCollection<PartyRef>, CancellationToken)"] = OneTenant,

        // Take no tenant at all: replay, rebuilds, maintenance and whole-database reads.
        ["LastSequenceAsync(CompanyId, String, CancellationToken)"] = WholeDatabase,
        ["LoadAsync(StreamId, CancellationToken)"] = WholeDatabase,
        ["PendingProjectionBuildsAsync(CancellationToken)"] = WholeDatabase,
        ["ReadJournalAsync(CancellationToken)"] = WholeDatabase,
        ["ReadLogAsync(CancellationToken)"] = WholeDatabase,
        ["RebuildAccountBalancesAsync(CancellationToken)"] = WholeDatabase,
        ["RebuildProjectionsAsync(CancellationToken)"] = WholeDatabase,
        ["ReplayAsync(CancellationToken)"] = WholeDatabase,
        ["RunPersonalDataMaintenanceAsync(CancellationToken)"] = WholeDatabase,
        ["StateAsync(StreamId, CancellationToken)"] = WholeDatabase,
        ["StreamsAsync(CancellationToken)"] = WholeDatabase,

        // Takes a command id and answers with its tenant (#998).
        ["FindTenantAsync(Guid, CancellationToken)"] =
            "Returns the id of the command's tenant and nothing else of the command. Only the host's workers call it, to act for the tenant of "
            + "an event of the log they follow; WL29 keeps it out of REST, MCP and plugin reads. " + OneTenant,
    };

    /// <summary>
    /// The kernel methods whose IL loads the tenant but whose SQL has no tenant filter (review of #458): the tenant
    /// reaches only the keyring or a context. The IL check proves that the parameter is used, not that it filters, so
    /// such methods pass TN10 unseen; they are listed here by hand, with the same rule as <see cref="IgnoresTenant"/>.
    /// </summary>
    private static readonly Dictionary<string, string> UsesTenantWithoutFiltering = new(StringComparer.Ordinal)
    {
        ["ExportPersonalDataAsync(TenantId, IReadOnlyList<PersonalDataSubject>, Boolean, CancellationToken)"] =
            "Filters the reasons in audit records by the tenant and uses it for the subjects' keyring; its reads of events, records and commands have no tenant filter. " + OneTenant,
        ["FindSubjectsAsync(TenantId, CompanyId, String, CancellationToken)"] =
            "Uses the tenant for the subjects' keyring only; its search has no tenant filter. " + OneTenant,
    };

    private static readonly Type Kernel = typeof(PostgresKernel);

    [Fact]
    public void TN10_every_kernel_read_that_ignores_the_tenant_is_on_the_allow_list()
    {
        var ignoring = AuditedMethods().Where(m => !UsesTenant(m)).Select(Signature).ToArray();

        var unlisted = ignoring.Where(s => !IgnoresTenant.ContainsKey(s)).Order(StringComparer.Ordinal).ToArray();

        Assert.True(
            unlisted.Length == 0,
            "These PostgresKernel methods ignore the tenant and are not on the allow-list (#449). Filter by the tenant, or add them "
            + "to KernelTenantReadAuditTests.IgnoresTenant with a reviewed reason:\n" + string.Join("\n", unlisted));
    }

    [Fact]
    public void TN11_every_allow_list_entry_is_a_kernel_method_that_still_ignores_the_tenant()
    {
        // [SCENARIO] A stale entry would let a later method with the same signature ignore the tenant unseen; a method
        // that now filters by tenant leaves the list.
        var audited = AuditedMethods().ToDictionary(Signature, StringComparer.Ordinal);

        var missing = IgnoresTenant.Keys.Where(s => !audited.ContainsKey(s)).ToArray();
        var nowUsing = IgnoresTenant.Keys.Where(s => audited.TryGetValue(s, out var m) && UsesTenant(m)).ToArray();

        Assert.True(missing.Length == 0, "Allow-list entries that are no PostgresKernel method any more:\n" + string.Join("\n", missing));
        Assert.True(nowUsing.Length == 0, "Allow-list entries that now use the tenant; take them off the list:\n" + string.Join("\n", nowUsing));
        Assert.All(IgnoresTenant, e => Assert.Contains("#266", e.Value, StringComparison.Ordinal));

        // The hand-listed methods that use the tenant without filtering by it must still exist and still load it.
        var unknown = UsesTenantWithoutFiltering.Keys.Where(s => !audited.TryGetValue(s, out var m) || !UsesTenant(m)).ToArray();
        Assert.True(unknown.Length == 0, "UsesTenantWithoutFiltering entries that are no PostgresKernel method using the tenant:\n" + string.Join("\n", unknown));
        Assert.All(UsesTenantWithoutFiltering, e => Assert.Contains("#266", e.Value, StringComparison.Ordinal));
    }

    [Fact]
    public void TN10_the_reads_the_issue_names_are_on_the_allow_list()
    {
        // [SCENARIO] #449 names these reads (PostgresKernel.cs lines 217–590 at 3a6d92f) as ignoring the tenant. If the
        // audit did not find them, the detector is broken, not the kernel fixed.
        string[] named =
        [
            "GetStateAsync", "ListIndexAsync", "SummarizeEntriesAsync", "SummarizePartyBalancesAsync",
            "SummarizeAccountBalancesAsync", "SummarizeJournalAsync", "FindJournalLinesAsync", "JournalPositionAsync",
            "ReadJournalBatchAsync",
        ];
        var listed = IgnoresTenant.Keys.Select(s => s[..s.IndexOf('(', StringComparison.Ordinal)]).ToHashSet(StringComparer.Ordinal);

        Assert.All(named, n => Assert.Contains(n, listed));
    }

    [Fact]
    public void TN12_the_detector_tells_a_method_that_uses_the_tenant_from_one_that_ignores_it()
    {
        // [SCENARIO] The audit is only as good as its IL check: it must see a use in plain, expression-bodied, async and
        // captured-in-a-lambda code, and must not see one where the tenant is only passed in.
        var sample = typeof(TenantUseSamples);
        bool Uses(string name) => UsesTenant(sample.GetMethod(name, BindingFlags.Public | BindingFlags.Instance)!);

        Assert.True(Uses(nameof(TenantUseSamples.SyncUses)));
        Assert.True(Uses(nameof(TenantUseSamples.ForwardsTenant)));
        Assert.True(Uses(nameof(TenantUseSamples.AsyncUses)));
        Assert.True(Uses(nameof(TenantUseSamples.AsyncUsesInLambda)));
        Assert.True(Uses(nameof(TenantUseSamples.AsyncUsesContext)));
        Assert.False(Uses(nameof(TenantUseSamples.SyncIgnores)));
        Assert.False(Uses(nameof(TenantUseSamples.AsyncIgnores)));
        Assert.False(Uses(nameof(TenantUseSamples.NoTenant)));
    }

    [Fact]
    public void TN12_the_audit_covers_the_explicit_interface_reads_and_the_tenant_taking_reads()
    {
        // [SCENARIO] Some kernel reads are explicit interface implementations; an audit of public methods alone would
        // skip them. Every method of the kernel that takes a TenantId is audited.
        var audited = AuditedMethods().ToHashSet();
        var takingTenant = AllInstanceMethods().Where(m => m.GetParameters().Any(p => p.ParameterType == typeof(TenantId))).ToArray();

        Assert.NotEmpty(takingTenant);
        var skipped = takingTenant.Where(m => !audited.Contains(m) && (m.IsPublic || IsInterfaceImplementation(m))).Select(Signature).ToArray();
        Assert.True(skipped.Length == 0, "Kernel methods that take a tenant but are not audited:\n" + string.Join("\n", skipped));
    }

    [Fact]
    public void TN13_the_idempotency_fingerprint_of_a_plan_and_of_a_command_includes_the_tenant()
    {
        // [SCENARIO] The kernel finds a retried command by its id. Only the fingerprint tells a retry from another
        // tenant's command with the same id, so it must differ by tenant and by nothing else here.
        var company = new CompanyId(Guid.NewGuid());
        var actor = new Actor("audit", ActorKind.System);
        var t1 = new CommandContext(new TenantId(Guid.NewGuid()), company, actor);
        var t2 = t1 with { Tenant = new TenantId(Guid.NewGuid()) };
        var command = new ProbeCommand(Guid.NewGuid());
        var plan = CommandPlan.Of(command);

        Assert.Equal(KernelIdempotency.PlanFingerprint(t1, plan), KernelIdempotency.PlanFingerprint(t1 with { }, plan));
        Assert.NotEqual(KernelIdempotency.PlanFingerprint(t1, plan), KernelIdempotency.PlanFingerprint(t2, plan));
        Assert.NotEqual(KernelIdempotency.CommandFingerprint(t1, command), KernelIdempotency.CommandFingerprint(t2, command));
    }

    // ---- the audit ----------------------------------------------------------------------------------------

    private static IEnumerable<MethodInfo> AllInstanceMethods() =>
        Kernel.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);

    private static bool IsInterfaceImplementation(MethodInfo method) =>
        Kernel.GetInterfaces().Any(i => Kernel.GetInterfaceMap(i).TargetMethods.Contains(method));

    /// <summary>Awaitable public instance methods and explicit interface implementations, without <c>DisposeAsync</c>.</summary>
    private static IEnumerable<MethodInfo> AuditedMethods() =>
        AllInstanceMethods()
            .Where(m => !m.IsSpecialName && m.Name != nameof(IAsyncDisposable.DisposeAsync)
                && (m.IsPublic || (m.IsPrivate && IsInterfaceImplementation(m)))
                && IsAwaitable(m.ReturnType));

    private static bool IsAwaitable(Type type) =>
        type == typeof(Task) || type == typeof(ValueTask)
        || (type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(Task<>) || type.GetGenericTypeDefinition() == typeof(ValueTask<>)));

    private static string Signature(MethodInfo method)
    {
        // Explicit implementations are named "Namespace.IFoo.Bar"; keep the member name.
        var name = method.Name[(method.Name.LastIndexOf('.') + 1)..];
        return $"{name}({string.Join(", ", method.GetParameters().Select(p => TypeName(p.ParameterType)))})";
    }

    private static string TypeName(Type type) =>
        type.IsGenericType
            ? $"{type.Name[..type.Name.IndexOf('`', StringComparison.Ordinal)]}<{string.Join(", ", type.GetGenericArguments().Select(TypeName))}>"
            : type.Name;

    /// <summary>True when the method has a tenant-carrying parameter and its body loads it.</summary>
    internal static bool UsesTenant(MethodInfo method)
    {
        var carriers = method.GetParameters().Where(p => p.ParameterType == typeof(TenantId) || p.ParameterType == typeof(CommandContext)).ToArray();
        return carriers.Any(p => LoadsParameter(method, p));
    }

    private static bool LoadsParameter(MethodInfo method, ParameterInfo parameter)
    {
        if (method.GetCustomAttribute<StateMachineAttribute>() is { } machine)
        {
            var type = machine.StateMachineType;
            var hoisted = type.GetField(parameter.Name!, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (hoisted is null)
            {
                return false; // the compiler hoists only the parameters the body reads
            }

            var moveNext = type.GetMethod("MoveNext", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
            return Il.Instructions(moveNext).Any(i =>
                (i.OpCode == OpCodes.Ldfld || i.OpCode == OpCodes.Ldflda)
                && ResolveField(moveNext, i.Token) is { } field
                && field.Name == hoisted.Name
                && Definition(field.DeclaringType) == type);
        }

        var index = parameter.Position + (method.IsStatic ? 0 : 1);
        return Il.Instructions(method).Any(i => i.LoadsArgument == index);
    }

    private static Type? Definition(Type? type) => type is { IsGenericType: true } ? type.GetGenericTypeDefinition() : type;

    private static FieldInfo? ResolveField(MethodInfo method, int token)
    {
        try
        {
            var owner = method.DeclaringType!;
            return method.Module.ResolveField(token, owner.IsGenericType ? owner.GetGenericArguments() : null, null);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>A command for the fingerprint check; never executed.</summary>
    private sealed record ProbeCommand(Guid CommandId) : Command(CommandId);
}

/// <summary>Methods with known tenant use, to prove the IL check (TN12).</summary>
#pragma warning disable CA1822, IDE0060 // the samples are instance methods with unused parameters on purpose
public sealed class TenantUseSamples
{
    public Guid SyncUses(TenantId tenant, Guid id) => tenant.Value == id ? id : Guid.Empty;

    public Task<Guid> ForwardsTenant(TenantId tenant, CancellationToken cancellationToken) => Task.FromResult(Echo(tenant));

    public async Task<Guid> AsyncUses(TenantId tenant, CancellationToken cancellationToken)
    {
        await Task.Yield();
        return tenant.Value;
    }

    public async Task<IReadOnlyList<Guid>> AsyncUsesInLambda(TenantId tenant, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        await Task.Yield();
        return ids.Where(i => i != tenant.Value).ToArray();
    }

    public async Task<string> AsyncUsesContext(CommandContext context, CancellationToken cancellationToken)
    {
        await Task.Yield();
        return context.Tenant.Value.ToString("D");
    }

    public Guid SyncIgnores(TenantId tenant, Guid id) => id;

    public async Task<Guid> AsyncIgnores(TenantId tenant, Guid id, CancellationToken cancellationToken)
    {
        await Task.Yield();
        return id;
    }

    public async Task<Guid> NoTenant(Guid id, CancellationToken cancellationToken)
    {
        await Task.Yield();
        return id;
    }

    private static Guid Echo(TenantId tenant) => tenant.Value;
}
#pragma warning restore CA1822, IDE0060

/// <summary>A minimal IL reader: opcodes, argument loads and metadata tokens.</summary>
internal static class Il
{
    private static readonly OpCode[] OneByte = new OpCode[0x100];
    private static readonly OpCode[] TwoByte = new OpCode[0x100];

    static Il()
    {
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            var code = (OpCode)field.GetValue(null)!;
            var value = unchecked((ushort)code.Value);
            if (code.Size == 1)
            {
                OneByte[value] = code;
            }
            else
            {
                TwoByte[value & 0xff] = code;
            }
        }
    }

    internal readonly record struct Instruction(OpCode OpCode, int Token, int? LoadsArgument);

    public static IEnumerable<Instruction> Instructions(MethodBase method)
    {
        var il = method.GetMethodBody()?.GetILAsByteArray() ?? [];
        var at = 0;
        while (at < il.Length)
        {
            var code = il[at] == 0xfe ? TwoByte[il[at + 1]] : OneByte[il[at]];
            at += code.Size;
            var token = 0;
            int? argument = null;
            switch (code.OperandType)
            {
                case OperandType.InlineNone:
                    break;
                case OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar:
                    if (code == OpCodes.Ldarg_S || code == OpCodes.Ldarga_S)
                    {
                        argument = il[at];
                    }

                    at += 1;
                    break;
                case OperandType.InlineVar:
                    if (code == OpCodes.Ldarg || code == OpCodes.Ldarga)
                    {
                        argument = BitConverter.ToUInt16(il, at);
                    }

                    at += 2;
                    break;
                case OperandType.InlineI8 or OperandType.InlineR:
                    at += 8;
                    break;
                case OperandType.InlineSwitch:
                    at += 4 + (4 * BitConverter.ToInt32(il, at));
                    break;
                default:
                    token = BitConverter.ToInt32(il, at);
                    at += 4;
                    break;
            }

            argument ??= code == OpCodes.Ldarg_0 ? 0 : code == OpCodes.Ldarg_1 ? 1 : code == OpCodes.Ldarg_2 ? 2 : code == OpCodes.Ldarg_3 ? 3 : null;
            yield return new Instruction(code, token, argument);
        }
    }
}

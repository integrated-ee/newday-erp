using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Cel;
using Cel.Checker;
using Cel.Common.Types;
using Cel.Common.Types.Ref;
using Google.Api.Expr.V1Alpha1;
using CelType = Google.Api.Expr.V1Alpha1.Type;

namespace NewDay.Kernel;

/// <summary>
/// Policy conditions in CEL (spec docs/specs/slice-4/policy-engine.md decision 3; spike Q7), behind the kernel's own
/// interface so the library can be replaced. A condition is type-checked against the command it names: every top-level
/// member of the command is a typed variable <c>payload.&lt;json name&gt;</c> (decimals as <c>double</c>, integers as
/// <c>int</c>, dates, ids and enums as <c>string</c>, nullable members as CEL wrapper types, anything else <c>dyn</c>),
/// with <c>actor.kind</c>, <c>actor.id</c> (strings), <c>sources</c> (<c>list(string)</c>: the kinds of a vouched provenance's
/// sources, the kernel's and its trusted workers') and <c>claimedSources</c> (<c>list(string)</c>: the kinds of a provenance
/// no one vouches for, such as a caller's envelope: unchecked claims, so a rule uses them only to tighten; review M1 of
/// #368). Evaluation is pure: no
/// clock, no I/O; text is always read in the invariant culture (Cel.NET 2.3.1 reads double literals in the current one).
/// <para>
/// Cost is bounded (review, 2 Dec): a condition is at most <see cref="MaxLength"/> characters, without comprehensions
/// (<c>all</c>, <c>exists</c>, <c>exists_one</c>, <c>map</c>, <c>filter</c>) or <c>matches()</c>, so its work is linear in
/// its size; Cel.NET has no runtime cost limit, so a condition whose expression has more than <see cref="MaxCost"/>
/// nodes is not evaluated (it fails, which denies). Compiled conditions are cached per tenant, a bounded number per
/// tenant and a bounded number of tenants; each compiled program has its own lock, none is shared by every tenant.
/// </para>
/// </summary>
internal static class PolicyConditions
{
    /// <summary>The longest condition a policy may hold, in characters.</summary>
    public const int MaxLength = 1000;

    /// <summary>The most expression nodes a condition is evaluated with.</summary>
    public const int MaxCost = 1000;

    private const string Payload = "payload.";

    private const string Derived = "derived.";

    private const int MaxNamesDerived = 4096;

    private const int MaxPerTenant = 256;

    private const int MaxTenants = 1024;

    // The key includes the command's declared facts types (spec policy-order-totals decision 2, review minor 5): the
    // declarations depend on the catalog, and one process may build several catalogs.
    private static readonly ConcurrentDictionary<TenantId, ConcurrentDictionary<(System.Type Command, string Facts, string Source), Compiled>> Cache = new();

    private static readonly ConcurrentDictionary<string, bool> DerivedNames = new(StringComparer.Ordinal);

    /// <summary>Why a condition is not allowed (rule and text), or null: too long, a comprehension or <c>matches()</c>.</summary>
    /// <param name="source">The condition.</param>
    public static (string Rule, string Message)? NotAllowed(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Length > MaxLength)
        {
            return ("max-length", string.Create(CultureInfo.InvariantCulture, $"A condition may be at most {MaxLength} characters; this one has {source.Length}."));
        }

        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var parsed = Env.NewEnv().Parse(source);
            if (parsed.HasIssues() || parsed.Ast is null)
            {
                // Not a valid expression: the type check reports it.
                return null;
            }

            return Walk(parsed.Ast.Expr);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return null;
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    /// <summary>True when a condition reads the variable <c>claimedSources</c> (false when it does not parse: the type check reports it).</summary>
    /// <param name="source">The condition.</param>
    public static bool NamesClaimedSources(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var parsed = Env.NewEnv().Parse(source);
            return !parsed.HasIssues() && parsed.Ast is not null && Names(parsed.Ast.Expr, "claimedSources");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return false;
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    /// <summary>
    /// True when a condition reads the variable <c>derived</c> at any position: a facts rule (spec policy-order-totals
    /// <i>Terms</i>). False when it does not parse (the type check reports it).
    /// </summary>
    /// <param name="source">The condition.</param>
    public static bool NamesDerived(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (DerivedNames.TryGetValue(source, out var known))
        {
            return known;
        }

        var culture = CultureInfo.CurrentCulture;
        bool names;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var parsed = Env.NewEnv().Parse(source);
            names = !parsed.HasIssues() && parsed.Ast is not null && Names(parsed.Ast.Expr, "derived");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            names = false;
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }

        if (DerivedNames.Count >= MaxNamesDerived)
        {
            DerivedNames.Clear();
        }

        DerivedNames[source] = names;
        return names;
    }

    private static bool Names(Expr? expr, string identifier) => expr is not null && expr.ExprKindCase switch
    {
        Expr.ExprKindOneofCase.IdentExpr => string.Equals(expr.IdentExpr.Name, identifier, StringComparison.Ordinal),
        Expr.ExprKindOneofCase.CallExpr => Names(expr.CallExpr.Target, identifier) || expr.CallExpr.Args.Any(a => Names(a, identifier)),
        Expr.ExprKindOneofCase.SelectExpr => Names(expr.SelectExpr.Operand, identifier),
        Expr.ExprKindOneofCase.ListExpr => expr.ListExpr.Elements.Any(e => Names(e, identifier)),
        Expr.ExprKindOneofCase.StructExpr => expr.StructExpr.Entries.Any(e => Names(e.MapKey, identifier) || Names(e.Value, identifier)),
        Expr.ExprKindOneofCase.ComprehensionExpr => true,
        _ => false,
    };

    /// <summary>Compiles a condition for a command type; the problem (a parse or type error) in plain text when it is not valid.</summary>
    /// <param name="tenant">The tenant whose policy holds it.</param>
    /// <param name="commandType">The command type the rule names.</param>
    /// <param name="factsTypes">The facts records the catalog declares on the command (variables <c>derived.&lt;member&gt;</c>).</param>
    /// <param name="source">The condition.</param>
    public static string? Check(TenantId tenant, System.Type commandType, IReadOnlyList<System.Type> factsTypes, string source) =>
        Compile(tenant, commandType, factsTypes, source).Problem;

    /// <summary>Evaluates a condition: true or false, or a failure (an evaluation error, a cost over the limit, or the condition does not compile).</summary>
    /// <param name="tenant">The tenant whose policy holds it.</param>
    /// <param name="command">The command.</param>
    /// <param name="factsTypes">The facts records the catalog declares on the command.</param>
    /// <param name="derived">The command's derived facts by member name; null when none were derived (every fact reads as null).</param>
    /// <param name="source">The condition.</param>
    /// <param name="actor">The command's actor.</param>
    /// <param name="sources">The kinds of the server's own provenance sources.</param>
    /// <param name="claimedSources">The kinds of the sources a caller claimed.</param>
    public static (bool Holds, string? Failure) Evaluate(
        TenantId tenant,
        Command command,
        IReadOnlyList<System.Type> factsTypes,
        IReadOnlyDictionary<string, JsonElement>? derived,
        string source,
        Actor actor,
        IReadOnlyList<string> sources,
        IReadOnlyList<string>? claimedSources = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        var compiled = Compile(tenant, command.GetType(), factsTypes, source);
        if (compiled.Program is null)
        {
            return (false, compiled.Problem);
        }

        if (compiled.Cost > MaxCost)
        {
            return (false, string.Create(CultureInfo.InvariantCulture, $"The condition costs {compiled.Cost}, more than the limit of {MaxCost}."));
        }

        var json = JsonSerializer.SerializeToElement(command, command.GetType(), KernelJson.Options);
        var variables = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["actor.kind"] = KernelJson.Serialize(actor.Kind).Trim('"'),
            ["actor.id"] = actor.Id,
            ["sources"] = sources.Cast<object>().ToList(),
            ["claimedSources"] = (claimedSources ?? []).Cast<object>().ToList(),
        };
        foreach (var member in compiled.Members)
        {
            variables[Payload + member.Name] = json.TryGetProperty(member.Name, out var value) ? member.Bind(value) : NullT.NullValue;
        }

        foreach (var fact in compiled.Facts)
        {
            variables[Derived + fact.Name] = derived is not null && derived.TryGetValue(fact.Name, out var value) ? fact.Bind(value) : NullT.NullValue;
        }

        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            IVal result;
            lock (compiled)
            {
                result = compiled.Program.Eval(variables).Val;
            }

            if (Err.IsError(result))
            {
                return (false, result.ToString() ?? "error");
            }

            return result.Type() == BoolT.BoolType
                ? (result.ConvertToNative(typeof(bool)) is true, null)
                : (false, $"The condition returned {result.Type()}, not bool.");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return (false, e.Message);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    private static Compiled Compile(TenantId tenant, System.Type commandType, IReadOnlyList<System.Type> factsTypes, string source)
    {
        ArgumentNullException.ThrowIfNull(commandType);
        ArgumentNullException.ThrowIfNull(factsTypes);
        ArgumentNullException.ThrowIfNull(source);
        var factsKey = string.Join('|', factsTypes.Select(t => t.AssemblyQualifiedName));
        if (!Cache.TryGetValue(tenant, out var conditions))
        {
            if (Cache.Count >= MaxTenants)
            {
                Cache.Clear();
            }

            conditions = Cache.GetOrAdd(tenant, static _ => new());
        }

        if (conditions.TryGetValue((commandType, factsKey, source), out var found))
        {
            return found;
        }

        if (conditions.Count >= MaxPerTenant)
        {
            conditions.Clear();
        }

        return conditions.GetOrAdd((commandType, factsKey, source), _ => Build(commandType, factsTypes, source));
    }

    /// <summary>The first thing in an expression policies do not allow, or null.</summary>
    private static (string Rule, string Message)? Walk(Expr? expr)
    {
        if (expr is null)
        {
            return null;
        }

        switch (expr.ExprKindCase)
        {
            case Expr.ExprKindOneofCase.ComprehensionExpr:
                return ("no-comprehensions", "A condition may not use all, exists, exists_one, map or filter.");
            case Expr.ExprKindOneofCase.CallExpr:
                if (string.Equals(expr.CallExpr.Function, "matches", StringComparison.Ordinal))
                {
                    return ("no-regex", "A condition may not use matches().");
                }

                return Walk(expr.CallExpr.Target) ?? expr.CallExpr.Args.Select(Walk).FirstOrDefault(r => r is not null);
            case Expr.ExprKindOneofCase.SelectExpr:
                return Walk(expr.SelectExpr.Operand);
            case Expr.ExprKindOneofCase.ListExpr:
                return expr.ListExpr.Elements.Select(Walk).FirstOrDefault(r => r is not null);
            case Expr.ExprKindOneofCase.StructExpr:
                return expr.StructExpr.Entries.Select(e => Walk(e.MapKey) ?? Walk(e.Value)).FirstOrDefault(r => r is not null);
            default:
                return null;
        }
    }

    /// <summary>The number of nodes of an expression: its cost bound (every node is evaluated at most once without comprehensions).</summary>
    private static int Nodes(Expr? expr) => expr is null ? 0 : expr.ExprKindCase switch
    {
        Expr.ExprKindOneofCase.CallExpr => 1 + Nodes(expr.CallExpr.Target) + expr.CallExpr.Args.Sum(Nodes),
        Expr.ExprKindOneofCase.SelectExpr => 1 + Nodes(expr.SelectExpr.Operand),
        Expr.ExprKindOneofCase.ListExpr => 1 + expr.ListExpr.Elements.Sum(Nodes),
        Expr.ExprKindOneofCase.StructExpr => 1 + expr.StructExpr.Entries.Sum(e => Nodes(e.MapKey) + Nodes(e.Value)),
        Expr.ExprKindOneofCase.ComprehensionExpr => MaxCost + 1,
        _ => 1,
    };

    private static Compiled Build(System.Type commandType, IReadOnlyList<System.Type> factsTypes, string source)
    {
        var members = Members(commandType);
        var facts = factsTypes.SelectMany(Members).ToList();
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var declarations = members.Select(m => Decls.NewVar(Payload + m.Name, m.Type)).ToList();
            declarations.AddRange(facts.Select(f => Decls.NewVar(Derived + f.Name, f.Type)));
            declarations.Add(Decls.NewVar("actor.kind", Decls.String));
            declarations.Add(Decls.NewVar("actor.id", Decls.String));
            declarations.Add(Decls.NewVar("sources", Decls.NewListType(Decls.String)));
            declarations.Add(Decls.NewVar("claimedSources", Decls.NewListType(Decls.String)));
            var env = Env.NewEnv(EnvOptions.Declarations(declarations));
            var parsed = env.Parse(source);
            if (parsed.HasIssues())
            {
                return new Compiled(null, members, facts, parsed.Issues.ToString(), 0);
            }

            var checkedAst = env.Check(parsed.Ast!);
            if (checkedAst.HasIssues())
            {
                return new Compiled(null, members, facts, checkedAst.Issues.ToString(), 0);
            }

            var ast = checkedAst.Ast!;
            if (!Equals(ast.ResultType, Decls.Bool))
            {
                return new Compiled(null, members, facts, $"A condition must be true or false (bool); this one is {ast.ResultType}.", 0);
            }

            return new Compiled(env.Program(ast, ProgramOptions.EvalOptions(EvalOption.OptOptimize)), members, facts, null, Nodes(ast.Expr));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return new Compiled(null, members, facts, e.Message, 0);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    /// <summary>
    /// The top-level members of a command (without <c>commandId</c>) or a facts record by JSON name, their CEL types and how
    /// a JSON value binds.
    /// </summary>
    private static List<Member> Members(System.Type commandType)
    {
        var info = KernelJson.Options.GetTypeInfo(commandType);
        var members = new List<Member>();
        foreach (var property in info.Properties)
        {
            if (string.Equals(property.Name, "commandId", StringComparison.Ordinal))
            {
                continue;
            }

            members.Add(MemberOf(property));
        }

        return members;
    }

    private static Member MemberOf(JsonPropertyInfo property)
    {
        var type = property.PropertyType;
        var underlying = Nullable.GetUnderlyingType(type);
        var nullable = underlying is not null || (!type.IsValueType && property.IsGetNullable);
        var scalar = underlying ?? type;
        (CelType Type, Func<JsonElement, object> Bind)? known =
            scalar == typeof(string) || scalar == typeof(Guid) || scalar == typeof(DateOnly) || scalar == typeof(DateTime)
                || scalar == typeof(DateTimeOffset) || scalar == typeof(TimeOnly) || scalar.IsEnum
                ? (Decls.String, e => e.GetString()!)
            : scalar == typeof(decimal) || scalar == typeof(double) || scalar == typeof(float) ? (Decls.Double, e => e.GetDouble())
            : scalar == typeof(int) || scalar == typeof(long) || scalar == typeof(short) || scalar == typeof(byte) ? (Decls.Int, e => e.GetInt64())
            : scalar == typeof(bool) ? (Decls.Bool, e => e.GetBoolean())
            : null;
        if (known is null)
        {
            return new Member(property.Name, Decls.Dyn, Native);
        }

        var (cel, bind) = known.Value;
        return new Member(
            property.Name,
            nullable ? Decls.NewWrapperType(cel) : cel,
            e => e.ValueKind == JsonValueKind.Null ? NullT.NullValue : bind(e));
    }

    /// <summary>A JSON value as CEL reads a <c>dyn</c>: maps, lists, doubles, strings, bools and null.</summary>
    private static object Native(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Object => e.EnumerateObject().ToDictionary(p => (object)p.Name, p => Native(p.Value)),
        JsonValueKind.Array => e.EnumerateArray().Select(Native).ToList(),
        JsonValueKind.String => e.GetString()!,
        JsonValueKind.Number => e.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => NullT.NullValue,
    };

    private sealed record Member(string Name, CelType Type, Func<JsonElement, object> Bind);

    private sealed record Compiled(IProgram? Program, IReadOnlyList<Member> Members, IReadOnlyList<Member> Facts, string? Problem, int Cost);
}

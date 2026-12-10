using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Contracts.Tests;

/// <summary>
/// #281, spec <c>docs/specs/explain-palette-et.md</c> section 5 (N8–N10): the runtime complement of
/// <see cref="NextStepCoverageTests"/>. Random sequences of every shipped command, built from the command records
/// themselves over a small key space, run through the whole shipped distribution in memory; every refusal that
/// suggests a command is collected, and each must have an en and et next step in the catalogue and suggest a command
/// on the surfaces. The catalogue <see cref="KernelProperties.Check"/> reads at run time is the generated one.
/// </summary>
public sealed class NextStepRuntimeCoverageTests
{
    private static readonly CompanyId Company = TestContexts.Default.Company;
    private static readonly Guid Customer = new("00000000-0000-4000-8000-00000000c0c1");
    private static readonly Guid Other = new("00000000-0000-4000-8000-0000000000b2");

    private const string SeedVariable = "NEWDAY_N9_SEED";

    private const string DefaultSeed = "0000000000J1";

    private const int Iterations = 600;

    private static ModuleCatalog Shipped() => ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules());

    [Fact]
    public void N8_the_runtime_catalogue_of_the_shipped_distribution_is_the_generated_one()
    {
        var metadata = JsonNode.Parse(File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "contracts", "ui-metadata.json")))!;
        var errors = metadata["messages"]!["errors"]!.AsObject();
        var generated = errors
            .Where(e => e.Value?["nextStep"] is JsonObject)
            .ToDictionary(e => e.Key, e => e.Value!["nextStep"]!.AsObject().Select(l => l.Key).Order(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);

        var runtime = NextStepCatalog.For(Shipped());

        Assert.Equal(metadata["languages"]!.AsArray().Select(l => (string)l!), runtime.Languages);
        Assert.Equal(
            generated.OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key}: {string.Join(",", g.Value)}"),
            runtime.NextSteps.OrderBy(n => n.Key, StringComparer.Ordinal).Select(n => $"{n.Key}: {string.Join(",", n.Value.Order(StringComparer.Ordinal))}"));
    }

    [Fact]
    public void N9_every_refusal_with_a_suggestion_in_random_runs_of_the_shipped_modules_has_an_en_and_et_next_step()
    {
        var catalog = Shipped();
        var nextSteps = NextStepCatalog.For(catalog);
        var surfaced = ContractSet.Generate(catalog).Commands.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        var commands = ShippedCommands.Gen(catalog);

        var suggested = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        var missing = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        var unsurfaced = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        var thrown = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);

        // A fixed seed, so a run is repeatable and CI sees the same sequences; set NEWDAY_N9_SEED to explore others.
        var seed = Environment.GetEnvironmentVariable(SeedVariable) is { Length: > 0 } given ? given : DefaultSeed;
        var pcg = PCG.Parse(seed);
        var sequences = commands.Array[1, 3].Array[1, 20];
        for (var iteration = 0; iteration < Iterations; iteration++)
        {
            var plans = sequences.Generate(pcg, null!, out _);
            {
                var kernel = NewDistributionKernel();
                foreach (var plan in plans)
                {
                    var steps = plan.OfType<Command>().DistinctBy(c => c.CommandId).ToArray();
                    if (steps.Length == 0)
                    {
                        continue;
                    }

                    ExecutionResult simulated, executed;
                    try
                    {
                        simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(steps));
                        executed = kernel.Execute(TestContexts.Default, CommandPlan.Of(steps));
                    }
#pragma warning disable CA1031 // collected, so the run goes on and the assertion below lists every plan that threw
                    catch (Exception e)
#pragma warning restore CA1031
                    {
                        thrown.TryAdd(string.Join("+", steps.Select(s => catalog.CommandName(s.GetType()))), $"{e.GetType().Name}: {e.Message}");
                        continue;
                    }

                    foreach (var error in simulated.Errors.Concat(executed.Errors).Where(e => e.Suggestion is not null))
                    {
                        suggested.TryAdd(error.Code, error.Suggestion!.Command);
                        if (!surfaced.Contains(error.Suggestion.Command))
                        {
                            unsurfaced.TryAdd($"{error.Code} suggests {error.Suggestion.Command}", 0);
                        }
                    }

                    foreach (var line in nextSteps.Missing(simulated.Errors.Concat(executed.Errors)))
                    {
                        missing.TryAdd(line, 0);
                    }
                }
            }
        }

        var report = $"Seed {seed} ({SeedVariable}), {Iterations} sequences. Refusals with a suggestion seen ({suggested.Count}): {string.Join(", ", suggested.Keys.Order(StringComparer.Ordinal))}."
            + (thrown.IsEmpty ? "" : $" Plans that threw ({thrown.Count}): {string.Join("; ", thrown.Select(t => $"{t.Key} -> {t.Value}"))}.");
        TestContext.Current.SendDiagnosticMessage(report);

        Assert.True(missing.IsEmpty, $"Refusals suggest a command but have no next step in every language ({missing.Count}): {string.Join("; ", missing.Keys.Order(StringComparer.Ordinal))}. {report}");
        Assert.True(unsurfaced.IsEmpty, $"Refusals suggest a command that is not on the surfaces (E28): {string.Join("; ", unsurfaced.Keys.Order(StringComparer.Ordinal))}. {report}");
        Assert.True(thrown.IsEmpty, $"Plans threw instead of refusing (an exception from a handler is a bug): {report}");

        // Guards the guard: the run reaches refusals with suggestions across the modules (about 30 codes of 17 areas
        // when this was written), so a generator that stopped building commands fails here.
        Assert.True(suggested.Count >= 15, report);
        Assert.True(suggested.Keys.Select(c => c[..c.IndexOf('.', StringComparison.Ordinal)]).Distinct(StringComparer.Ordinal).Count() >= 8, report);
    }

    [Fact]
    public void N10_the_shipped_command_generator_builds_most_shipped_commands()
    {
        // Guards N9: commands the generator cannot build are never run, so their refusals would go unseen.
        var catalog = Shipped();
        var built = ShippedCommands.Buildable(catalog);
        var unbuilt = catalog.Commands.Values.Except(built, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

        Assert.True(unbuilt.Length * 10 <= catalog.Commands.Count, $"The generator cannot build {unbuilt.Length} of {catalog.Commands.Count} commands: {string.Join(", ", unbuilt)}");
    }

    /// <summary>The shipped distribution with a company on the Estonian pack and one customer, as in <see cref="ErrorArgsAndSuggestionTests"/>.</summary>
    private static InMemoryKernel NewDistributionKernel()
    {
        var kernel = new InMemoryKernel(Shipped());
        foreach (Command command in new Command[]
        {
            new CreateCompany(Guid.NewGuid(), Company.Value, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode),
            new CreateCustomer(Guid.NewGuid(), Customer, "Acme OÜ", EstonianPostingGroups.Domestic, 14, "10000001", "EE100000001", "Tartu mnt 1, Tallinn", VatTreatment: PartyVatTreatment.Domestic),
        })
        {
            var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, $"Setup {ContractNameAttribute.Of(command.GetType())}: {KernelJson.Canonical(result.Errors)}");
        }

        return kernel;
    }

    /// <summary>
    /// Random instances of every shipped command record, built through its constructor from small pools of values (the
    /// seeded company and customer, a few codes, dates in and after the open year), so commands meet each other's
    /// records and refusals. A constructor that rejects its arguments gives no command.
    /// </summary>
    private static class ShippedCommands
    {
        private static readonly object Fail = new();

        /// <summary>Stands for null inside generators, which hold no nulls.</summary>
        private static readonly object Null = new();

        private static readonly string[] Strings =
        [
            "", "X", "A-1", "EUR", "USD", "EE", "1000", "1200", "4000", "10000001", "EE100000001", "someone@example.com",
            EstonianPostingGroups.Domestic, EstonianPostingGroups.Services, EstonianTaxCategories.Standard, EstonianLocalizationModule.PackCode,
        ];

        private static readonly object[] Guids = [Company.Value, Customer, Other];

        private static readonly object[] Dates = [new DateOnly(2026, 1, 15), new DateOnly(2026, 6, 30), new DateOnly(2027, 3, 1)];

        public static Gen<Command?> Gen(ModuleCatalog catalog) =>
            CsCheck.Gen.OneOf(catalog.Commands.Keys.OrderBy(t => t.FullName, StringComparer.Ordinal).Select(Command).ToArray());

        public static string[] Buildable(ModuleCatalog catalog) =>
            catalog.Commands
                .Where(c => Enumerable.Range(0, 40).Select(_ => Command(c.Key).Single()).Any(x => x is not null))
                .Select(c => c.Value)
                .ToArray();

        private static Gen<Command?> Command(Type type) => Value(type, nullable: false, depth: 0).Select(v => (Command?)(v as Command));

        private static Gen<object> Value(Type type, bool nullable, int depth)
        {
            var value = Core(type, depth);
            return nullable ? CsCheck.Gen.Frequency((1, (IGen<object>)CsCheck.Gen.Const(Null)), (4, value)) : value;
        }

        private static Gen<object> Core(Type type, int depth)
        {
            if (Nullable.GetUnderlyingType(type) is { } underlying)
            {
                return Value(underlying, nullable: true, depth);
            }

            if (type == typeof(string))
            {
                return CsCheck.Gen.OneOf<object>(Strings);
            }

            if (type == typeof(Guid))
            {
                return CsCheck.Gen.OneOf<object>(Guids);
            }

            if (type == typeof(bool))
            {
                return CsCheck.Gen.OneOf<object>(true, false);
            }

            if (type == typeof(int))
            {
                return CsCheck.Gen.OneOf<object>(0, 1, 14, -1);
            }

            if (type == typeof(long))
            {
                return CsCheck.Gen.OneOf<object>(0L, 1L, 100L);
            }

            if (type == typeof(decimal))
            {
                return CsCheck.Gen.OneOf<object>(0m, 1m, 100m, 12.345m, -10m);
            }

            if (type == typeof(DateOnly))
            {
                return CsCheck.Gen.OneOf<object>(Dates);
            }

            if (type == typeof(DateTimeOffset))
            {
                return CsCheck.Gen.OneOf<object>(new DateTimeOffset(2026, 6, 30, 10, 0, 0, TimeSpan.Zero));
            }

            if (type == typeof(TimeOnly))
            {
                return CsCheck.Gen.OneOf<object>(new TimeOnly(9, 0));
            }

            if (type.IsEnum)
            {
                return CsCheck.Gen.OneOf<object>(Enum.GetValues(type).Cast<object>().ToArray());
            }

            if (type == typeof(JsonElement))
            {
                return CsCheck.Gen.Const<object>(() => JsonElement.Parse("{}"));
            }

            if (typeof(JsonNode).IsAssignableFrom(type))
            {
                return CsCheck.Gen.Const<object>(() => new JsonObject());
            }

            if (Collection(type, depth) is { } collection)
            {
                return collection;
            }

            if (depth > 4)
            {
                return CsCheck.Gen.Const<object>(Fail);
            }

            if (type.IsAbstract || type.IsInterface)
            {
                var concrete = type.Assembly.GetExportedTypes().Where(t => !t.IsAbstract && !t.IsInterface && type.IsAssignableFrom(t) && !t.ContainsGenericParameters).ToArray();
                return concrete.Length == 0
                    ? CsCheck.Gen.Const<object>(Fail)
                    : CsCheck.Gen.OneOf(concrete.Select(t => (IGen<object>)Core(t, depth + 1)).ToArray());
            }

            var constructor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).FirstOrDefault();
            if (constructor is null)
            {
                return type.IsValueType ? CsCheck.Gen.Const(() => Activator.CreateInstance(type) ?? Fail) : CsCheck.Gen.Const<object>(Fail);
            }

            var nullability = new NullabilityInfoContext();
            var arguments = CsCheck.Gen.Const<object[]>([]);
            foreach (var parameter in constructor.GetParameters())
            {
                var argument = parameter.Name == "CommandId" && parameter.ParameterType == typeof(Guid)
                    ? CsCheck.Gen.Guid.Select(g => (object)g)
                    : Value(parameter.ParameterType, nullability.Create(parameter).ReadState == NullabilityState.Nullable, depth + 1);
                arguments = CsCheck.Gen.Select(arguments, argument, (list, value) => (object[])[.. list, value]);
            }

            return arguments.Select(list =>
            {
                if (list.Any(a => ReferenceEquals(a, Fail)))
                {
                    return Fail;
                }

                try
                {
                    return constructor.Invoke([.. list.Select(a => ReferenceEquals(a, Null) ? null : a)]);
                }
                catch (TargetInvocationException)
                {
                    return Fail; // the record rejects these values, e.g. a malformed code
                }
            });
        }

        /// <summary>Arrays, lists, sets and dictionaries of zero to two generated elements; null for any other type.</summary>
        private static Gen<object>? Collection(Type type, int depth)
        {
            if (type.IsArray)
            {
                return Elements(type.GetElementType()!, depth).Select(a => (object?)a ?? Fail);
            }

            if (!type.IsGenericType)
            {
                return null;
            }

            var definition = type.GetGenericTypeDefinition();
            var args = type.GetGenericArguments();
            if (definition == typeof(IReadOnlyList<>) || definition == typeof(IList<>) || definition == typeof(IEnumerable<>)
                || definition == typeof(IReadOnlyCollection<>) || definition == typeof(ICollection<>))
            {
                return Elements(args[0], depth).Select(a => (object?)a ?? Fail);
            }

            if (definition == typeof(List<>) || definition == typeof(HashSet<>) || definition == typeof(SortedSet<>))
            {
                return Elements(args[0], depth).Select(a => a is null ? Fail : Activator.CreateInstance(type, a) ?? Fail);
            }

            if (definition == typeof(IReadOnlySet<>) || definition == typeof(ISet<>))
            {
                var set = typeof(HashSet<>).MakeGenericType(args[0]);
                return Elements(args[0], depth).Select(a => a is null ? Fail : Activator.CreateInstance(set, a) ?? Fail);
            }

            if (definition == typeof(IReadOnlyDictionary<,>) || definition == typeof(IDictionary<,>) || definition == typeof(Dictionary<,>))
            {
                var dictionary = typeof(Dictionary<,>).MakeGenericType(args);
                return CsCheck.Gen.Select(Value(args[0], false, depth + 1), Value(args[1], false, depth + 1), CsCheck.Gen.Bool, (key, value, empty) =>
                {
                    if (ReferenceEquals(key, Fail) || ReferenceEquals(value, Fail) || ReferenceEquals(key, Null))
                    {
                        return Fail;
                    }

                    var instance = (System.Collections.IDictionary)Activator.CreateInstance(dictionary)!;
                    if (!empty)
                    {
                        instance[key] = ReferenceEquals(value, Null) ? null : value;
                    }

                    return instance;
                });
            }

            return null;
        }

        /// <summary>A typed array of zero to two elements; null when an element cannot be built.</summary>
        private static Gen<Array?> Elements(Type element, int depth) =>
            Value(element, nullable: false, depth + 1).Array[0, 2].Select(values =>
            {
                if (values.Any(v => ReferenceEquals(v, Fail)))
                {
                    return null;
                }

                var array = Array.CreateInstance(element, values.Length);
                for (var i = 0; i < values.Length; i++)
                {
                    array.SetValue(ReferenceEquals(values[i], Null) ? null : values[i], i);
                }

                return array;
            });
    }
}

using System.Reflection;

namespace NewDay.Kernel.Testing;

/// <summary>
/// The next steps of the messages catalogue as the contract generator collects them (ADR 0016): a code has a next
/// step in a language when a public literal string constant of a public static class in one of the code assemblies
/// carries its <see cref="TextAttribute"/> message and a <see cref="NextStepAttribute"/> in that language. Read at run
/// time, so a refusal is checked by the code it carries, however it was built (a helper, a string literal, a class of
/// any name, a suggestion added later), which a scan of the source cannot see (#281).
/// </summary>
public sealed class NextStepCatalog
{
    /// <summary>The base language; every catalogue has it.</summary>
    public const string BaseLanguage = "en";

    private readonly Dictionary<string, HashSet<string>> _nextSteps;

    private readonly Dictionary<string, HashSet<string>> _texts;

    private NextStepCatalog(IReadOnlyList<string> languages, Dictionary<string, HashSet<string>> nextSteps, Dictionary<string, HashSet<string>> texts)
    {
        Languages = languages;
        _nextSteps = nextSteps;
        _texts = texts;
    }

    /// <summary>The catalogue's languages: the base language and every language a code text is declared in, in order.</summary>
    public IReadOnlyList<string> Languages { get; }

    /// <summary>The codes with a next step, each with the languages it has one in.</summary>
    public IReadOnlyDictionary<string, IReadOnlySet<string>> NextSteps =>
        _nextSteps.ToDictionary(n => n.Key, n => (IReadOnlySet<string>)n.Value, StringComparer.Ordinal);

    /// <summary>
    /// The catalogue of a kernel with <paramref name="catalog"/> installed: the codes of the kernel, of every installed
    /// module's assembly and command and event assembly (the assemblies the generator reads), and of the assemblies
    /// they reference that can declare code texts (a module raising another module's code).
    /// </summary>
    /// <param name="catalog">The installed modules.</param>
    public static NextStepCatalog For(ModuleCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return From(CodeAssemblies(catalog));
    }

    /// <summary>The catalogue of the codes declared in <paramref name="assemblies"/>.</summary>
    /// <param name="assemblies">The assemblies whose public static classes declare codes.</param>
    public static NextStepCatalog From(IEnumerable<Assembly> assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        var languages = new SortedSet<string>(StringComparer.Ordinal);
        var nextSteps = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var codeTexts = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var field in assemblies.Distinct()
            .SelectMany(a => a.GetExportedTypes())
            .Where(t => t is { IsAbstract: true, IsSealed: true })
            .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.Static))
            .Where(f => f.IsLiteral && f.FieldType == typeof(string)))
        {
            var texts = field.GetCustomAttributes<TextAttribute>(false).Select(t => t.Language).ToArray();
            if (texts.Length == 0)
            {
                continue; // the generator leaves a constant without texts out, next step and all
            }

            languages.UnionWith(texts);
            var textCode = (string)field.GetRawConstantValue()!;
            if (!codeTexts.TryGetValue(textCode, out var textSet))
            {
                codeTexts[textCode] = textSet = new HashSet<string>(StringComparer.Ordinal);
            }

            textSet.UnionWith(texts);
            if (field.GetCustomAttribute<FactKindAttribute>(false) is not null)
            {
                continue; // a fact code, not an error code
            }

            var steps = field.GetCustomAttributes<NextStepAttribute>(false).Select(n => n.Language).ToArray();
            if (steps.Length == 0)
            {
                continue;
            }

            var code = (string)field.GetRawConstantValue()!;
            if (!nextSteps.TryGetValue(code, out var set))
            {
                nextSteps[code] = set = new HashSet<string>(StringComparer.Ordinal);
            }

            set.UnionWith(steps);
        }

        languages.Remove(BaseLanguage);
        return new NextStepCatalog([BaseLanguage, .. languages], nextSteps, codeTexts);
    }

    /// <summary>The languages <paramref name="code"/> has no next step in; empty when it has one in every language.</summary>
    /// <param name="code">The error code.</param>
    public IReadOnlyList<string> MissingLanguages(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        var have = _nextSteps.GetValueOrDefault(code);
        return Languages.Where(l => have is null || !have.Contains(l)).ToArray();
    }

    /// <summary>The languages <paramref name="code"/> has no <see cref="TextAttribute"/> text in; empty when it has one in every language.</summary>
    /// <param name="code">The error or warning code.</param>
    public IReadOnlyList<string> MissingTextLanguages(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        var have = _texts.GetValueOrDefault(code);
        return Languages.Where(l => have is null || !have.Contains(l)).ToArray();
    }

    /// <summary>
    /// One line per error that carries a suggestion but whose code lacks a next step in a language of the catalogue,
    /// e.g. <c>toy.account-not-found (suggests toy.open-account): no next step in en, et</c>; each code once.
    /// </summary>
    /// <param name="errors">The refusals to check.</param>
    public IReadOnlyList<string> Missing(IEnumerable<TypedError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        return errors
            .Where(e => e.Suggestion is not null)
            .Select(e => (Error: e, Missing: MissingLanguages(e.Code)))
            .Where(e => e.Missing.Count > 0)
            .DistinctBy(e => e.Error.Code, StringComparer.Ordinal)
            .Select(e => $"{e.Error.Code} (suggests {e.Error.Suggestion!.Command}): no next step in {string.Join(", ", e.Missing)}")
            .ToArray();
    }

    private static HashSet<Assembly> CodeAssemblies(ModuleCatalog catalog)
    {
        var abstractions = typeof(TypedError).Assembly;
        var roots = new[] { abstractions, typeof(ModuleCatalog).Assembly }
            .Concat(catalog.ModuleAssemblies)
            .Concat(catalog.Commands.Keys.Concat(catalog.Events.Keys).Select(t => t.Assembly))
            .Distinct()
            .ToList();
        var seen = new HashSet<Assembly>(roots);
        var queue = new Queue<Assembly>(roots);
        while (queue.Count > 0)
        {
            var assembly = queue.Dequeue();
            foreach (var name in assembly.GetReferencedAssemblies())
            {
                Assembly referenced;
                try
                {
                    referenced = Assembly.Load(name);
                }
                catch (Exception e) when (e is FileNotFoundException or FileLoadException or BadImageFormatException)
                {
                    continue; // not deployed with the tests, or not a .NET assembly: it can declare no texts here
                }

                // Only an assembly that references the abstractions can carry code texts; this skips the framework.
                if (seen.Contains(referenced)
                    || !(referenced == abstractions || referenced.GetReferencedAssemblies().Any(r => r.Name == abstractions.GetName().Name)))
                {
                    continue;
                }

                seen.Add(referenced);
                queue.Enqueue(referenced);
            }
        }

        return seen;
    }
}

/// <summary>
/// Next-step coverage at run time (spec <c>docs/specs/explain-palette-et.md</c> decision 7, #281): a refusal that
/// suggests a command has a next step in every language of the catalogue, so no screen shows the suggestion's English
/// reason. <see cref="KernelProperties.Check"/> applies it to every plan it runs.
/// </summary>
public static class NextStepAssert
{
    /// <summary>Fails unless every error of <paramref name="result"/> that carries a suggestion has a next step in every language.</summary>
    /// <param name="catalog">The catalogue's next steps.</param>
    /// <param name="result">A simulated or executed plan.</param>
    /// <exception cref="ScenarioFailedException">A refusal suggests a command but its code has no next step in some language.</exception>
    public static void EveryRefusalWithASuggestionHasANextStep(NextStepCatalog catalog, ExecutionResult result)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(result);
        var missing = catalog.Missing(result.Errors);
        if (missing.Count > 0)
        {
            throw new ScenarioFailedException(
                $"A refusal suggests a command, but the catalogue has no next step for it in every language ({string.Join(", ", catalog.Languages)}); "
                + $"add [NextStep] texts on the code's constant: {string.Join("; ", missing)}");
        }
    }
}

/// <summary>
/// The warning rule at run time (spec <c>docs/specs/command-warnings.md</c> section 8): every warning a step carries is
/// listed in the table with args of their kinds (<see cref="ShippedWarnings.Violation"/>) and has a text in every language
/// of the catalogue. <see cref="KernelProperties.Check"/> applies it to every plan it runs.
/// </summary>
public static class WarningAssert
{
    /// <summary>Fails unless every warning of every step of <paramref name="result"/> keeps the rule.</summary>
    /// <param name="catalog">The catalogue's texts.</param>
    /// <param name="table">The warning table.</param>
    /// <param name="result">A simulated or executed plan.</param>
    /// <exception cref="ScenarioFailedException">A warning breaks the rule.</exception>
    public static void EveryWarningIsListedWithItsTexts(NextStepCatalog catalog, IReadOnlyList<WarningRule> table, ExecutionResult result)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(result);
        foreach (var warning in result.Steps.SelectMany(s => s.Warnings).Concat(result.Warnings))
        {
            if (ShippedWarnings.Violation(warning, table) is { } violation)
            {
                throw new ScenarioFailedException(violation);
            }

            var missing = catalog.MissingTextLanguages(warning.Code);
            if (missing.Count > 0)
            {
                throw new ScenarioFailedException(
                    $"Warning {warning.Code} has no text in {string.Join(", ", missing)}: add [Text] attributes on its code's constant.");
            }
        }
    }
}

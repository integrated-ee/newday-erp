using System.Globalization;
using System.Text.Json.Nodes;
using Cel;
using Cel.Checker;
using Cel.Common.Types;
using Cel.Common.Types.Ref;
using Google.Api.Expr.V1Alpha1;

namespace PluginSpike.Policy;

/// <summary>
/// CEL through Cel.NET. Every schema leaf is declared as a typed, dotted variable
/// (<c>payload.amount : double</c>), so the standard CEL checker rejects unknown fields and type
/// mismatches before the policy is used. Values are bound by the same paths at evaluation time.
/// </summary>
public sealed class CelLanguage : IConditionLanguage
{
    public string Name => "CEL";

    public string SourceOf(PolicyRule rule) => rule.Cel;

    public ICondition Compile(string source, CommandSchema schema)
    {
        var decls = schema.Fields.Values.Select(f => Decls.NewVar(f.Path, CelType(f))).ToList();
        var env = Env.NewEnv(EnvOptions.Declarations(decls));

        var parsed = ParseInvariant(env, source);
        if (parsed.HasIssues())
        {
            throw new PolicyCompileException(PolicyErrorCodes.ParseError, parsed.Issues.ToString());
        }

        var checkedAst = env.Check(parsed.Ast!);
        if (checkedAst.HasIssues())
        {
            var text = checkedAst.Issues.ToString();
            var code = text.Contains("undeclared reference", StringComparison.Ordinal)
                ? PolicyErrorCodes.UnknownField
                : PolicyErrorCodes.TypeError;
            throw new PolicyCompileException(code, text);
        }

        var ast = checkedAst.Ast!;
        if (!Equals(ast.ResultType, Decls.Bool))
        {
            throw new PolicyCompileException(PolicyErrorCodes.TypeError, $"a condition must be bool, this one is {ast.ResultType}");
        }

        var program = env.Program(ast, ProgramOptions.EvalOptions(EvalOption.OptOptimize));
        return new CelCondition(program, schema);
    }

    /// <summary>
    /// Cel.NET 2.3.1 parses double literals with <c>double.Parse(text)</c> in the current culture,
    /// so <c>5000.0</c> is a parse error on a machine set to Estonian (decimal comma). Parse under
    /// the invariant culture until that is fixed upstream.
    /// </summary>
    public static Env.AstIssuesTuple ParseInvariant(Env env, string source)
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            return env.Parse(source);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    private static Google.Api.Expr.V1Alpha1.Type CelType(SchemaField f) => f switch
    {
        // A nullable scalar is a CEL wrapper type: checked like the scalar, and may be null.
        { Nullable: true, Kind: not FieldKind.Array } => Decls.NewWrapperType(Scalar(f.Kind)),
        { Kind: FieldKind.Array } => Decls.NewListType(Decls.Dyn),
        _ => Scalar(f.Kind),
    };

    private static Google.Api.Expr.V1Alpha1.Type Scalar(FieldKind kind) => kind switch
    {
        FieldKind.Text => Decls.String,
        FieldKind.Number => Decls.Double,
        FieldKind.WholeNumber => Decls.Int,
        FieldKind.Boolean => Decls.Bool,
        _ => throw new NotSupportedException(kind.ToString()),
    };

    private sealed class CelCondition(IProgram program, CommandSchema schema) : ICondition
    {
        public bool Evaluate(JsonNode envelope)
        {
            IVal result;
            try
            {
                var vars = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (var (path, value) in schema.Flatten(envelope))
                {
                    vars[path] = value ?? NullT.NullValue;
                }

                result = program.Eval(vars).Val;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                throw new PolicyEvaluationException(ex.Message, ex);
            }

            if (Err.IsError(result))
            {
                throw new PolicyEvaluationException(result.ToString() ?? "error");
            }

            if (result.Type() != BoolT.BoolType)
            {
                throw new PolicyEvaluationException($"condition returned {result.Type()}, not bool");
            }

            return result.ConvertToNative(typeof(bool)) is true;
        }
    }
}

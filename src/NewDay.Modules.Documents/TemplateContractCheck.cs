using System.Collections;
using System.Reflection;
using Fluid;
using Fluid.Ast;
using NewDay.Kernel;

namespace NewDay.Modules.Documents;

/// <summary>
/// Checks every variable path of a parsed template against a document type's data contract (spec D4): the roots
/// <c>document</c> (the model type) and <c>render</c>, variables bound by <c>for</c>, <c>tablerow</c>,
/// <c>assign</c> and <c>capture</c>, and <c>forloop.*</c>. Members are the model types' public properties in
/// snake_case, as Fluid exposes them; lists have <c>size</c>, <c>first</c> and <c>last</c>, texts <c>size</c>. An
/// unknown path is an error whose rule is the path as written, so it can never print as an empty string. Including
/// or rendering other files is refused: templates have no file provider.
/// </summary>
internal sealed class TemplateContractCheck : AstVisitor
{
    private static readonly string[] LoopMembers = ["index", "index0", "rindex", "rindex0", "first", "last", "length", "parentloop", "col", "col0", "col_first", "col_last", "row"];

    private readonly string _field;
    private readonly Type _renderType;
    private readonly List<Dictionary<string, Shape>> _scopes = [];
    private readonly List<TypedError> _errors = [];
    private readonly HashSet<string> _reported = new(StringComparer.Ordinal);

    private TemplateContractCheck(Type modelType, Type renderType, string field)
    {
        _field = field;
        _renderType = renderType;
        _scopes.Add(new Dictionary<string, Shape>(StringComparer.Ordinal)
        {
            ["document"] = Shape.Of(modelType),
            ["render"] = Shape.Of(renderType),
        });
    }

    /// <summary>The problems of one template part.</summary>
    /// <param name="template">The parsed part.</param>
    /// <param name="modelType">The document type's model.</param>
    /// <param name="renderType">The type of <c>render</c>.</param>
    /// <param name="field">The part's field: <c>body</c>, <c>header</c> or <c>footer</c>.</param>
    public static IReadOnlyList<TypedError> Run(IFluidTemplate template, Type modelType, Type renderType, string field)
    {
        var check = new TemplateContractCheck(modelType, renderType, field);
        check.VisitTemplate(template);
        return check._errors;
    }

    /// <summary>Every class type reachable from the roots through public properties and list elements, for Fluid's member access.</summary>
    /// <param name="roots">The root types.</param>
    public static IReadOnlyList<Type> ObjectTypes(params Type[] roots)
    {
        var seen = new List<Type>();
        var queue = new Queue<Type>(roots);
        while (queue.Count > 0)
        {
            var type = queue.Dequeue();
            var shape = Shape.Of(type);
            if (shape.Kind == ShapeKind.List)
            {
                queue.Enqueue(shape.Type!);
                continue;
            }

            if (shape.Kind != ShapeKind.Object || seen.Contains(type))
            {
                continue;
            }

            seen.Add(type);
            foreach (var property in Shape.Properties(type))
            {
                queue.Enqueue(Shape.Unwrap(property.PropertyType));
            }
        }

        return seen;
    }

    /// <summary>The deepest nesting of tags and expressions a template may have.</summary>
    internal const int MaxNesting = 100;

    private int _depth;

    /// <inheritdoc />
    public override Statement Visit(Statement statement) => Nested(() => base.Visit(statement), statement);

    /// <inheritdoc />
    public override Expression Visit(Expression expression) => Nested(() => base.Visit(expression), expression);

    /// <inheritdoc />
    public override Expression VisitOtherExpression(Expression expression) =>
        expression is DocumentTemplateEngine.TimedExpression timed ? Visit(timed.Inner) : base.VisitOtherExpression(expression);

    /// <summary>Visits a node unless the template nests deeper than <see cref="MaxNesting"/> (or the stack runs short).</summary>
    private T Nested<T>(Func<T> visit, T node)
    {
        if (_depth >= MaxNesting || !System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            Limit("nesting", "The {0} nests tags or expressions more than 100 deep.", "nesting-depth");
            return node;
        }

        _depth++;
        try
        {
            return visit();
        }
        finally
        {
            _depth--;
        }
    }

    /// <inheritdoc />
    protected override Expression VisitMemberExpression(MemberExpression memberExpression)
    {
        ArgumentNullException.ThrowIfNull(memberExpression);
        Resolve(memberExpression, report: true);
        foreach (var segment in memberExpression.Segments)
        {
            if (segment is IndexerSegment indexer)
            {
                Visit(indexer.Expression);
            }
        }

        return memberExpression;
    }

    /// <inheritdoc />
    protected override Statement VisitForStatement(ForStatement forStatement)
    {
        ArgumentNullException.ThrowIfNull(forStatement);
        VisitIfAny(forStatement.Source);
        VisitIfAny(forStatement.Range);
        VisitIfAny(forStatement.Limit);
        VisitIfAny(forStatement.Offset);
        var element = forStatement.Source is { } source ? TypeOf(source).Element() : Shape.Number;
        Loop(forStatement.Identifier, element, "forloop", forStatement.Statements);
        if (forStatement.Else is { } otherwise)
        {
            Visit(otherwise);
        }

        return forStatement;
    }

    /// <inheritdoc />
    protected override Statement VisitTableRowStatement(TableRowStatement tableRowStatement)
    {
        ArgumentNullException.ThrowIfNull(tableRowStatement);
        VisitIfAny(tableRowStatement.Source);
        VisitIfAny(tableRowStatement.Limit);
        VisitIfAny(tableRowStatement.Offset);
        VisitIfAny(tableRowStatement.Cols);
        Loop(tableRowStatement.Identifier, TypeOf(tableRowStatement.Source).Element(), "tablerowloop", tableRowStatement.Statements);
        return tableRowStatement;
    }

    /// <inheritdoc />
    protected override Statement VisitAssignStatement(AssignStatement assignStatement)
    {
        ArgumentNullException.ThrowIfNull(assignStatement);
        Visit(assignStatement.Value);
        _scopes[0][assignStatement.Identifier] = TypeOf(assignStatement.Value);
        return assignStatement;
    }

    /// <inheritdoc />
    protected override Statement VisitCaptureStatement(CaptureStatement captureStatement)
    {
        // Captured text builds up in memory before anything can count it: templates print, they do not capture.
        if (_reported.Add("tag:capture"))
        {
            _errors.Add(new TypedError(DocumentErrors.TemplateSyntax, $"The {_field} uses the 'capture' tag, which templates may not use.", _field, "no-capture"));
        }

        return captureStatement;
    }

    /// <inheritdoc />
    protected override Statement VisitIncludeStatement(IncludeStatement includeStatement)
    {
        Refuse("include");
        return includeStatement;
    }

    /// <inheritdoc />
    protected override Statement VisitRenderStatement(RenderStatement renderStatement)
    {
        Refuse("render");
        return renderStatement;
    }

    /// <inheritdoc />
    protected override Statement VisitFromStatement(FromStatement fromStatement)
    {
        Refuse("from");
        return fromStatement;
    }

    /// <inheritdoc />
    protected override Statement VisitRawStatement(RawStatement rawStatement)
    {
        if (_reported.Add("tag:raw"))
        {
            _errors.Add(new TypedError(DocumentErrors.TemplateSyntax, $"The {_field} uses the 'raw' tag, which templates may not use.", _field, "no-raw"));
        }

        return rawStatement;
    }

    /// <inheritdoc />
    protected override Expression VisitRangeExpression(RangeExpression rangeExpression)
    {
        ArgumentNullException.ThrowIfNull(rangeExpression);

        // A range allocates every number it spans, whatever the step limit says: only small literal ranges.
        if (rangeExpression.From is not LiteralExpression { Value: Fluid.Values.NumberValue from }
            || rangeExpression.To is not LiteralExpression { Value: Fluid.Values.NumberValue to }
            || to.ToNumberValue() - from.ToNumberValue() + 1 > MaxRange)
        {
            Limit("range", "The {0} uses a range that is not two numbers spanning at most 10,000.", "range-literal-small");
        }

        return base.VisitRangeExpression(rangeExpression);
    }

    /// <inheritdoc />
    protected override Expression VisitFilterExpression(FilterExpression filterExpression)
    {
        ArgumentNullException.ThrowIfNull(filterExpression);
        if (!AllowedFilters.Contains(filterExpression.Name))
        {
            if (_reported.Add("filter:" + filterExpression.Name))
            {
                _errors.Add(new TypedError(
                    DocumentErrors.TemplateFilterNotAllowed,
                    $"The {_field} uses the filter '{filterExpression.Name}', which templates may not use. Allowed: {string.Join(", ", AllowedFilters.Order(StringComparer.Ordinal))}.",
                    _field,
                    filterExpression.Name));
            }
        }

        return base.VisitFilterExpression(filterExpression);
    }

    /// <summary>The longest range a template may write: <c>(1..10000)</c>.</summary>
    internal const int MaxRange = 10_000;

    /// <summary>
    /// The filters templates may use: the document filters and standard ones whose output is bounded by their input.
    /// Left out: <c>raw</c> (skips HTML encoding) and the ones that grow text or lists (<c>append</c>, <c>prepend</c>,
    /// <c>replace</c>, <c>join</c> and the like), so a template cannot build unbounded output in memory.
    /// </summary>
    internal static IReadOnlySet<string> AllowedFilters { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "money", "price", "number", "quantity", "percent", "date",
        "default", "upcase", "downcase", "capitalize", "strip", "lstrip", "rstrip", "escape", "truncate", "truncatewords",
        "size", "first", "last", "plus", "minus", "times", "divided_by", "modulo", "round", "ceil", "floor", "abs",
        "at_least", "at_most", "where", "map", "sort", "reverse",
    };

    private void Limit(string what, string messageFormat, string rule)
    {
        if (_reported.Add("limit:" + what))
        {
            _errors.Add(new TypedError(DocumentErrors.TemplateLimitExceeded, string.Format(System.Globalization.CultureInfo.InvariantCulture, messageFormat, _field), _field, rule));
        }
    }

    private void Refuse(string tag)
    {
        if (_reported.Add("tag:" + tag))
        {
            _errors.Add(new TypedError(
                DocumentErrors.TemplateSyntax,
                $"The {_field} uses the '{tag}' tag; templates cannot include other files.",
                _field,
                "no-includes"));
        }
    }

    private void VisitIfAny(Expression? expression)
    {
        if (expression is not null)
        {
            Visit(expression);
        }
    }

    private void Loop(string identifier, Shape element, string loopName, IReadOnlyList<Statement> statements)
    {
        _scopes.Add(new Dictionary<string, Shape>(StringComparer.Ordinal) { [identifier] = element, [loopName] = Shape.LoopInfo });
        foreach (var statement in statements)
        {
            Visit(statement);
        }

        _scopes.RemoveAt(_scopes.Count - 1);
    }

    private Shape TypeOf(Expression expression) => expression switch
    {
        MemberExpression member => Resolve(member, report: false),
        RangeExpression => Shape.ListOf(Shape.Number),
        LiteralExpression => Shape.Any,
        _ => Shape.Any,
    };

    private Shape Lookup(string name)
    {
        for (var i = _scopes.Count - 1; i >= 0; i--)
        {
            if (_scopes[i].TryGetValue(name, out var shape))
            {
                return shape;
            }
        }

        return Shape.Unknown;
    }

    /// <summary>The shape a path resolves to; an unknown path is reported (once per path) and resolves to anything.</summary>
    private Shape Resolve(MemberExpression expression, bool report)
    {
        var path = "";
        Shape current = Shape.Unknown;
        for (var i = 0; i < expression.Segments.Count; i++)
        {
            var segment = expression.Segments[i];
            switch (segment)
            {
                case IdentifierSegment identifier when i == 0:
                    path = identifier.Identifier;
                    current = Lookup(identifier.Identifier);
                    break;
                case IdentifierSegment identifier:
                    path += "." + identifier.Identifier;
                    CheckTimestamp(current, identifier.Identifier, path);
                    current = current.Member(identifier.Identifier);
                    break;
                case IndexerSegment indexer:
                    var literal = (indexer.Expression as LiteralExpression)?.Value.ToStringValue();
                    path += "[" + (literal ?? "…") + "]";
                    if (indexer.Expression is LiteralExpression { Value: Fluid.Values.StringValue } && literal is not null)
                    {
                        CheckTimestamp(current, literal, path);
                        current = current.Member(literal);
                    }
                    else
                    {
                        current = current.Element();
                    }

                    break;
                default:
                    current = Shape.Any;
                    break;
            }

            if (current.Kind == ShapeKind.Unknown)
            {
                break;
            }
        }

        if (current.Kind != ShapeKind.Unknown)
        {
            return current;
        }

        var full = string.Concat(expression.Segments.Select((s, i) => s switch
        {
            IdentifierSegment id => (i == 0 ? "" : ".") + id.Identifier,
            IndexerSegment ix => "[" + ((ix.Expression as LiteralExpression)?.Value.ToStringValue() ?? "…") + "]",
            _ => "",
        }));
        if (report && _reported.Add(full))
        {
            _errors.Add(new TypedError(
                DocumentErrors.TemplateUnknownField,
                $"The {_field} uses '{full}', which is not a field of the document's data contract.",
                _field,
                full));
        }

        return Shape.Any;
    }

    /// <summary>
    /// Refuses a timestamp member (<see cref="DateTimeOffset"/> or <see cref="DateTime"/>) of the data contract other
    /// than <c>render.time</c> (spec company-time-zone Z42): the engine knows the company's zone of <c>render.time</c>
    /// only, so any other timestamp would print its UTC date. Reported once per path; the rule is the path.
    /// </summary>
    private void CheckTimestamp(Shape owner, string member, string path)
    {
        if (owner.Kind != ShapeKind.Object
            || Shape.Properties(owner.Type!).FirstOrDefault(p => MemberNameStrategies.RenameSnakeCase(p) == member) is not { } property)
        {
            return;
        }

        var type = Shape.Unwrap(property.PropertyType);
        if ((type != typeof(DateTimeOffset) && type != typeof(DateTime))
            || (owner.Type == _renderType && property.Name == nameof(RenderValues.Time)))
        {
            return;
        }

        if (_reported.Add("timestamp:" + path))
        {
            _errors.Add(new TypedError(
                DocumentErrors.TemplateTimestampNotAllowed,
                $"The {_field} uses '{path}', a timestamp; documents print dates, and only render.time may be a timestamp.",
                _field,
                path));
        }
    }

    /// <summary>What kind of value a path holds.</summary>
    internal enum ShapeKind
    {
        /// <summary>No such field.</summary>
        Unknown,

        /// <summary>Anything (a filter's result, an assigned literal): every member is accepted.</summary>
        Any,

        /// <summary>Text: has <c>size</c>.</summary>
        Text,

        /// <summary>A number, a date or a flag: no members.</summary>
        Scalar,

        /// <summary>A list: <c>size</c>, <c>first</c>, <c>last</c>, indexers.</summary>
        List,

        /// <summary>A model type: its snake_case properties.</summary>
        Object,

        /// <summary><c>forloop</c> or <c>tablerowloop</c>.</summary>
        Loop,
    }

    /// <summary>The shape of a value: its kind and, for objects its type, for lists its element type.</summary>
    /// <param name="Kind">The kind.</param>
    /// <param name="Type">The object type or the list's element type, or null.</param>
    internal sealed record Shape(ShapeKind Kind, Type? Type = null)
    {
        public static Shape Unknown { get; } = new(ShapeKind.Unknown);

        public static Shape Any { get; } = new(ShapeKind.Any);

        public static Shape Text { get; } = new(ShapeKind.Text);

        public static Shape Number { get; } = new(ShapeKind.Scalar, typeof(decimal));

        public static Shape LoopInfo { get; } = new(ShapeKind.Loop);

        public static Shape ListOf(Shape element) => element.Kind == ShapeKind.Scalar ? new(ShapeKind.List, element.Type) : new(ShapeKind.List, typeof(object));

        public static Shape Of(Type type)
        {
            type = Unwrap(type);
            if (type == typeof(string) || type == typeof(Guid) || type.IsEnum)
            {
                return Text;
            }

            if (type.IsPrimitive || type == typeof(decimal) || type == typeof(DateOnly) || type == typeof(DateTimeOffset) || type == typeof(DateTime))
            {
                return new(ShapeKind.Scalar, type);
            }

            if (type == typeof(object))
            {
                return Any;
            }

            if (typeof(IEnumerable).IsAssignableFrom(type))
            {
                var element = type.IsArray
                    ? type.GetElementType()!
                    : type.GetInterfaces().Append(type).FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0] ?? typeof(object);
                return new(ShapeKind.List, element);
            }

            return new(ShapeKind.Object, type);
        }

        public static Type Unwrap(Type type) => Nullable.GetUnderlyingType(type) ?? type;

        public static IEnumerable<PropertyInfo> Properties(Type type) =>
            type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0 && p.Name != "EqualityContract");

        public Shape Member(string name) => Kind switch
        {
            ShapeKind.Any => Any,
            ShapeKind.Loop => LoopMembers.Contains(name, StringComparer.Ordinal) ? Any : Unknown,
            ShapeKind.Text => name == "size" ? Number : Unknown,
            ShapeKind.List => name switch
            {
                "size" => Number,
                "first" or "last" => Element(),
                _ => Unknown,
            },
            ShapeKind.Object => Properties(Type!).FirstOrDefault(p => MemberNameStrategies.RenameSnakeCase(p) == name) is { } property
                ? Of(property.PropertyType)
                : Unknown,
            _ => Unknown,
        };

        public Shape Element() => Kind switch
        {
            ShapeKind.List => Of(Type!),
            ShapeKind.Unknown => Unknown,
            ShapeKind.Any => Any,
            _ => Any,
        };
    }
}

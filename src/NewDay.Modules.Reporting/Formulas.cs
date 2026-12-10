using System.Globalization;

namespace NewDay.Modules.Reporting;

/// <summary>
/// A report formula (spec "Formulas"): numbers, codes, <c>+ - * /</c>, unary minus, parentheses, <c>sum(A..B)</c>,
/// <c>sum(A, B, ...)</c>, <c>abs(x)</c> and <c>divnz(a, b)</c>. Not Turing-complete: no variables, conditions or
/// recursion. Parsing and evaluation are pure.
/// </summary>
internal abstract record Formula
{
    /// <summary>The codes the formula reads, in formula order (a range's codes once bound, in definition order).</summary>
    public abstract IEnumerable<string> References();

    /// <summary>
    /// The value over <paramref name="value"/>: null when an operand is empty or a division is by zero (except
    /// <c>divnz</c>, which gives 0); unrounded.
    /// </summary>
    /// <param name="value">The (shown) value of a code.</param>
    public decimal? Evaluate(Func<string, decimal?> value)
    {
        try
        {
            return Eval(value);
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    protected internal abstract decimal? Eval(Func<string, decimal?> value);

    /// <summary>Resolves every <c>sum(A..B)</c> to the codes between A and B in <paramref name="order"/>.</summary>
    /// <param name="order">The codes a formula may name, in definition order.</param>
    /// <param name="unknown">The first code that is not in <paramref name="order"/>, or null.</param>
    public abstract Formula Bind(IReadOnlyList<string> order, ref string? unknown);

    /// <summary>The most characters of a formula (spec R14).</summary>
    public const int MaxLength = 1000;

    /// <summary>The most tokens of a formula: numbers, codes, operators, brackets, commas and <c>..</c> (spec R14).</summary>
    public const int MaxTokens = 500;

    /// <summary>The most levels of nesting: each open bracket, function bracket and unary minus adds one (spec R14).</summary>
    public const int MaxNesting = 32;

    /// <summary>
    /// Parses a formula; null when it is missing, malformed or past a limit. The length and token limits are checked
    /// before parsing and the nesting limit while parsing, so no input recurses deeper than <see cref="MaxNesting"/> levels.
    /// </summary>
    /// <param name="text">The formula.</param>
    public static Formula? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxLength)
        {
            return null;
        }

        var tokens = Tokenize(text);
        if (tokens is null)
        {
            return null;
        }

        var parser = new Parser(tokens);
        var formula = parser.Expression();
        return formula is not null && parser.AtEnd ? formula : null;
    }

    private static List<string>? Tokenize(string text)
    {
        var tokens = new List<string>();
        var i = 0;
        while (i < text.Length)
        {
            if (tokens.Count > MaxTokens)
            {
                return null;
            }

            var c = text[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (char.IsAsciiDigit(c))
            {
                var start = i;
                while (i < text.Length && char.IsAsciiDigit(text[i]))
                {
                    i++;
                }

                if (i + 1 < text.Length && text[i] == '.' && char.IsAsciiDigit(text[i + 1]))
                {
                    i++;
                    while (i < text.Length && char.IsAsciiDigit(text[i]))
                    {
                        i++;
                    }
                }

                tokens.Add(text[start..i]);
            }
            else if (char.IsAsciiLetter(c) || c == '_')
            {
                var start = i;
                while (i < text.Length && (char.IsAsciiLetterOrDigit(text[i]) || text[i] == '_'))
                {
                    i++;
                }

                tokens.Add(text[start..i]);
            }
            else if (c == '.' && i + 1 < text.Length && text[i + 1] == '.')
            {
                tokens.Add("..");
                i += 2;
            }
            else if ("+-*/(),".Contains(c, StringComparison.Ordinal))
            {
                tokens.Add(c.ToString());
                i++;
            }
            else
            {
                return null;
            }
        }

        return tokens.Count > MaxTokens ? null : tokens;
    }

    private static decimal? Arithmetic(char op, decimal? left, decimal? right)
    {
        if (left is not { } a || right is not { } b)
        {
            return null;
        }

        return op switch
        {
            '+' => a + b,
            '-' => a - b,
            '*' => a * b,
            _ => b == 0m ? null : a / b,
        };
    }

    private sealed class Parser(List<string> tokens)
    {
        private int _at;
        private int _depth;

        public bool AtEnd => _at == tokens.Count;

        private string? Peek => _at < tokens.Count ? tokens[_at] : null;

        public Formula? Expression()
        {
            var left = Term();
            while (left is not null && Peek is "+" or "-")
            {
                var op = tokens[_at++][0];
                var right = Term();
                left = right is null ? null : new Binary(op, left, right);
            }

            return left;
        }

        private Formula? Term()
        {
            var left = Unary();
            while (left is not null && Peek is "*" or "/")
            {
                var op = tokens[_at++][0];
                var right = Unary();
                left = right is null ? null : new Binary(op, left, right);
            }

            return left;
        }

        private Formula? Unary()
        {
            if (Peek == "-")
            {
                _at++;
                return Nested(() => Unary() is { } operand ? new Negate(operand) : null);
            }

            return Primary();
        }

        private Formula? Primary()
        {
            var token = Peek;
            if (token is null)
            {
                return null;
            }

            if (token == "(")
            {
                _at++;
                return Nested(() => Expression() is { } inner && Take(")") ? inner : null);
            }

            if (char.IsAsciiDigit(token[0]))
            {
                _at++;
                return decimal.TryParse(token, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) ? new Number(number) : null;
            }

            if (!char.IsAsciiLetter(token[0]) && token[0] != '_')
            {
                return null;
            }

            _at++;
            if (Peek != "(")
            {
                return new Reference(token);
            }

            _at++;
            return Nested(() => token.ToLowerInvariant() switch
            {
                "sum" => Sum(),
                "abs" => Arguments(1) is [var x] ? new Absolute(x) : null,
                "divnz" => Arguments(2) is [var a, var b] ? new DivideNonZero(a, b) : null,
                _ => null,
            });
        }

        /// <summary>Parses one level deeper; null past <see cref="MaxNesting"/> levels, before recursing any further.</summary>
        private Formula? Nested(Func<Formula?> parse)
        {
            if (++_depth > MaxNesting)
            {
                return null;
            }

            var parsed = parse();
            _depth--;
            return parsed;
        }

        private Formula? Sum()
        {
            // sum(A..B): a range of codes; otherwise sum(x, y, ...) of expressions.
            if (_at + 2 < tokens.Count && tokens[_at + 1] == ".." && IsCode(tokens[_at]) && IsCode(tokens[_at + 2]))
            {
                var from = tokens[_at];
                var to = tokens[_at + 2];
                _at += 3;
                return Take(")") ? new Range(from, to) : null;
            }

            var items = new List<Formula>();
            do
            {
                if (Expression() is not { } item)
                {
                    return null;
                }

                items.Add(item);
            }
            while (Take(","));
            return Take(")") ? new Sum(items) : null;
        }

        private List<Formula>? Arguments(int count)
        {
            var items = new List<Formula>();
            do
            {
                if (Expression() is not { } item)
                {
                    return null;
                }

                items.Add(item);
            }
            while (Take(","));
            return Take(")") && items.Count == count ? items : null;
        }

        private bool Take(string token)
        {
            if (Peek != token)
            {
                return false;
            }

            _at++;
            return true;
        }

        private static bool IsCode(string token) => char.IsAsciiLetter(token[0]) || token[0] == '_';
    }

    private sealed record Number(decimal Value) : Formula
    {
        public override IEnumerable<string> References() => [];

        protected internal override decimal? Eval(Func<string, decimal?> value) => Value;

        public override Formula Bind(IReadOnlyList<string> order, ref string? unknown) => this;
    }

    private sealed record Reference(string Code) : Formula
    {
        public override IEnumerable<string> References() => [Code];

        protected internal override decimal? Eval(Func<string, decimal?> value) => value(Code);

        public override Formula Bind(IReadOnlyList<string> order, ref string? unknown)
        {
            if (!order.Contains(Code, StringComparer.Ordinal))
            {
                unknown ??= Code;
            }

            return this;
        }
    }

    private sealed record Negate(Formula Operand) : Formula
    {
        public override IEnumerable<string> References() => Operand.References();

        protected internal override decimal? Eval(Func<string, decimal?> value) => -Operand.Eval(value);

        public override Formula Bind(IReadOnlyList<string> order, ref string? unknown) => new Negate(Operand.Bind(order, ref unknown));
    }

    private sealed record Binary(char Op, Formula Left, Formula Right) : Formula
    {
        public override IEnumerable<string> References() => Left.References().Concat(Right.References());

        protected internal override decimal? Eval(Func<string, decimal?> value) => Arithmetic(Op, Left.Eval(value), Right.Eval(value));

        public override Formula Bind(IReadOnlyList<string> order, ref string? unknown)
        {
            var left = Left.Bind(order, ref unknown);
            var right = Right.Bind(order, ref unknown);
            return new Binary(Op, left, right);
        }
    }

    private sealed record Absolute(Formula Operand) : Formula
    {
        public override IEnumerable<string> References() => Operand.References();

        protected internal override decimal? Eval(Func<string, decimal?> value) => Operand.Eval(value) is { } x ? Math.Abs(x) : null;

        public override Formula Bind(IReadOnlyList<string> order, ref string? unknown) => new Absolute(Operand.Bind(order, ref unknown));
    }

    private sealed record DivideNonZero(Formula Dividend, Formula Divisor) : Formula
    {
        public override IEnumerable<string> References() => Dividend.References().Concat(Divisor.References());

        protected internal override decimal? Eval(Func<string, decimal?> value)
        {
            var a = Dividend.Eval(value);
            var b = Divisor.Eval(value);
            return a is null || b is null ? null : b == 0m ? 0m : a / b;
        }

        public override Formula Bind(IReadOnlyList<string> order, ref string? unknown)
        {
            var a = Dividend.Bind(order, ref unknown);
            var b = Divisor.Bind(order, ref unknown);
            return new DivideNonZero(a, b);
        }
    }

    private sealed record Sum(IReadOnlyList<Formula> Items) : Formula
    {
        public override IEnumerable<string> References() => Items.SelectMany(i => i.References());

        protected internal override decimal? Eval(Func<string, decimal?> value)
        {
            var total = 0m;
            foreach (var item in Items)
            {
                if (item.Eval(value) is not { } x)
                {
                    return null;
                }

                total += x;
            }

            return total;
        }

        public override Formula Bind(IReadOnlyList<string> order, ref string? unknown)
        {
            var items = new List<Formula>();
            foreach (var item in Items)
            {
                items.Add(item.Bind(order, ref unknown));
            }

            return new Sum(items);
        }
    }

    /// <summary><c>sum(A..B)</c> before binding: the codes from A to B in definition order.</summary>
    private sealed record Range(string From, string To) : Formula
    {
        public override IEnumerable<string> References() => [From, To];

        protected internal override decimal? Eval(Func<string, decimal?> value) =>
            throw new InvalidOperationException("A range is evaluated once bound.");

        public override Formula Bind(IReadOnlyList<string> order, ref string? unknown)
        {
            var from = IndexOf(order, From);
            var to = IndexOf(order, To);
            if (from < 0 || to < 0)
            {
                unknown ??= from < 0 ? From : To;
                return this;
            }

            var (low, high) = from <= to ? (from, to) : (to, from);
            return new Sum([.. order.Skip(low).Take(high - low + 1).Select(c => (Formula)new Reference(c))]);
        }

        private static int IndexOf(IReadOnlyList<string> order, string code)
        {
            for (var i = 0; i < order.Count; i++)
            {
                if (string.Equals(order[i], code, StringComparison.Ordinal))
                {
                    return i;
                }
            }

            return -1;
        }
    }
}

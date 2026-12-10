using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using Fluid;
using Fluid.Ast;
using Fluid.Values;
using NewDay.Kernel;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("NewDay.Modules.Documents.Tests")]

namespace NewDay.Modules.Documents;

/// <summary>What a render needs besides the template and the model. Templates see it as <c>render.*</c>.</summary>
/// <param name="Language">The language of the formatting filters (<see cref="DocumentLanguages"/>); <c>render.language</c>.</param>
/// <param name="RenderTime">The time printed as <c>render.time</c>; never the clock.</param>
/// <param name="IsDraft">True for previews and drafts (<c>render.is_draft</c>): the template prints its watermark.</param>
/// <param name="Template">The template being rendered (<c>render.template_code</c>, <c>render.template_version</c>), or null.</param>
/// <param name="TimeZone">
/// The company's IANA time zone: the <c>date</c> filter prints a timestamp (<c>render.time</c>) as its date in this zone
/// (<see cref="NewDay.Kernel.CompanyTime.Today"/>); null, blank or unknown means the UTC date. Dates (<see cref="DateOnly"/>)
/// print as they are in every zone (spec company-time-zone Z34, Z35).
/// </param>
public sealed record RenderSettings(string Language, DateTimeOffset RenderTime, bool IsDraft = false, TemplateRef? Template = null, string? TimeZone = null);

/// <summary>A file the PDF renderer receives with the HTML, e.g. a font the style sheet references by file name.</summary>
/// <param name="FileName">The file name, e.g. <c>Roboto-Regular.ttf</c>.</param>
/// <param name="MediaType">The media type.</param>
/// <param name="Content">The bytes.</param>
public sealed record RenderAsset(string FileName, string MediaType, byte[] Content);

/// <summary>A rendered template: the page and its running header and footer, as complete HTML documents, and the assets they use.</summary>
/// <param name="Html">The page (<c>index.html</c>).</param>
/// <param name="HeaderHtml">The header (<c>header.html</c>), or null.</param>
/// <param name="FooterHtml">The footer (<c>footer.html</c>), or null.</param>
/// <param name="Assets">The fonts the page embeds.</param>
public sealed record RenderedHtml(string Html, string? HeaderHtml, string? FooterHtml, IReadOnlyList<RenderAsset> Assets)
{
    /// <summary>
    /// The content hash of the rendered document: lowercase hex SHA-256 of the UTF-8 bytes of
    /// <c>Html + "\0" + (HeaderHtml ?? "") + "\0" + (FooterHtml ?? "")</c>. Assets are fonts shipped with the module
    /// and are not part of it. Recorded on <see cref="DocumentRendered.HtmlSha256"/>; the same posted document,
    /// template version, render time and time zone always give the same value, while the PDF's own bytes need not (see
    /// the spec's determinism note).
    /// </summary>
    public string ContentSha256 =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Html + "\0" + (HeaderHtml ?? "") + "\0" + (FooterHtml ?? ""))));
}

/// <summary>The outcome of a render: the HTML, or the template's typed errors.</summary>
/// <param name="Html">The HTML, or null when there are errors.</param>
/// <param name="Errors">The errors; empty on success.</param>
public sealed record TemplateRenderResult(RenderedHtml? Html, IReadOnlyList<TypedError> Errors)
{
    /// <summary>True when the template rendered.</summary>
    public bool Succeeded => Errors.Count == 0 && Html is not null;
}

/// <summary>The execution limits every render runs under (Fluid "is not a security sandbox", so every limit is set).</summary>
/// <param name="MaxSteps">Template steps: 1,000,000.</param>
/// <param name="MaxRecursion">Nesting of includes and blocks: 32.</param>
/// <param name="MaxOutputLength">Characters of output: 5,000,000.</param>
public sealed record TemplateLimits(int MaxSteps, int MaxRecursion, int MaxOutputLength);

/// <summary>
/// The Liquid template engine (Fluid): checks templates against a document type's data contract and renders a
/// model to HTML. Deterministic: the same content, model and settings give byte-identical HTML. Only the model's
/// types are readable (snake_case members), there is no file provider, and data is HTML-encoded on output.
/// Filters, formatted in <see cref="RenderSettings.Language"/> by <see cref="DocumentFormatting"/>:
/// <c>money</c>, <c>price</c>, <c>number</c>, <c>quantity</c>, <c>percent</c>, <c>date</c>.
/// </summary>
public static class DocumentTemplateEngine
{
    private const string LanguageKey = "newday.language";
    private const string DecimalsKey = "newday.decimals";
    private const string GuardKey = "newday.guard";

    private static readonly FluidParser Parser = CreateParser();

    /// <summary>Encodes everything that could be markup; leaves letters of every script as they are, so the HTML stays readable.</summary>
    private static readonly HtmlEncoder Encoder = HtmlEncoder.Create(UnicodeRanges.All);

    /// <summary>The limits: 1,000,000 steps, recursion 32, 5,000,000 characters.</summary>
    public static TemplateLimits Limits { get; } = new(100_000, 32, 5_000_000);

    /// <summary>The largest body or style sheet a template may have, in characters (128 KiB).</summary>
    public const int MaxBodyLength = 128 * 1024;

    /// <summary>The largest header or footer a template may have, in characters (16 KiB).</summary>
    public const int MaxHeaderLength = 16 * 1024;

    /// <summary>
    /// The stack of the thread templates are parsed, checked and rendered on: deep nesting must end in a typed error,
    /// never in a stack overflow that ends the process (the size limits and the nesting limit keep well below it).
    /// </summary>
    private const int TemplateStack = 64 * 1024 * 1024;

    // After Limits: static initializers run in declaration order.
    private static readonly TemplateOptions Options = CreateOptions();

    /// <summary>
    /// Checks a template: Liquid syntax (<c>template.syntax</c>, the message naming the line) and every variable path
    /// against the contract of <paramref name="documentType"/> (<c>template.unknown-field</c>, rule = the path), for
    /// body, header and footer (field <c>body</c>, <c>header</c>, <c>footer</c>). Roots are <c>document</c> and
    /// <c>render</c>; variables bound by <c>for</c> and <c>assign</c> and <c>forloop.*</c> resolve.
    /// </summary>
    /// <param name="documentType">The document type.</param>
    /// <param name="content">The template.</param>
    /// <returns>Every problem found; empty when the template is valid.</returns>
    public static IReadOnlyList<TypedError> Check(string documentType, TemplateContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var modelType = ModelTypeOf(documentType)
            ?? throw new ArgumentException($"'{documentType}' is not a document type.", nameof(documentType));
        return OnTemplateThread(() => CheckParts(modelType, content), null) ?? [TooSlow("body")];
    }

    private static List<TypedError> CheckParts(Type modelType, TemplateContent content)
    {
        var errors = new List<TypedError>();
        foreach (var (field, length) in new[] { ("body", content.Body?.Length ?? 0), ("css", content.Css?.Length ?? 0), ("header", content.Header?.Length ?? 0), ("footer", content.Footer?.Length ?? 0) })
        {
            var max = field is "body" or "css" ? MaxBodyLength : MaxHeaderLength;
            if (length > max)
            {
                errors.Add(new TypedError(
                    DocumentErrors.TemplateTooLarge,
                    string.Create(CultureInfo.InvariantCulture, $"The {field} has {length} characters; at most {max} are allowed."),
                    field,
                    "template-size"));
            }
        }

        if (errors.Count > 0)
        {
            return errors;
        }

        foreach (var (field, source) in Parts(content))
        {
            if (!TryParse(source, field, out var template, out var syntax))
            {
                errors.Add(syntax);
                continue;
            }

            errors.AddRange(TemplateContractCheck.Run(template, modelType, typeof(RenderValues), field));
        }

        return errors;
    }

    /// <summary>Renders a model. A template problem (including <c>template.limit-exceeded</c>) is returned as errors, never thrown.</summary>
    /// <param name="content">The template.</param>
    /// <param name="model">The model.</param>
    /// <param name="settings">Language, render time, draft flag.</param>
    public static TemplateRenderResult Render(TemplateContent content, IDocumentModel model, RenderSettings settings)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(settings);

        // Parse, check and render on a thread with a large stack, and give up waiting a little after the time limit.
        return Render(content, model, settings, MaxRenderTime);
    }

    /// <summary>Renders with another time limit: tests show the clock stops a render without waiting five seconds.</summary>
    internal static TemplateRenderResult Render(TemplateContent content, IDocumentModel model, RenderSettings settings, TimeSpan maxTime) =>
        OnTemplateThread(() => RenderCore(content, model, settings, maxTime), maxTime + TimeSpan.FromSeconds(2))
            ?? new TemplateRenderResult(null, [TooSlow("body")]);

    private static TemplateRenderResult RenderCore(TemplateContent content, IDocumentModel model, RenderSettings settings, TimeSpan maxTime)
    {
        // render.time is the same instant, handed to Liquid in the company's offset: the date filter prints a timestamp's
        // date in its own offset, so render.time prints the company's date while dates (midnight +00:00) never move.
        var render = new RenderValues(settings.Language, InZone(settings.RenderTime, settings.TimeZone), settings.IsDraft, settings.Template?.Code, settings.Template?.Version);

        // The same checks as at define time, also for templates that never went through define (system defaults).
        var problems = ModelTypeOf(model.Type) is { } modelType ? CheckParts(modelType, content) : [];
        if (problems.Count > 0)
        {
            return new TemplateRenderResult(null, problems);
        }

        var outputs = new Dictionary<string, string>(StringComparer.Ordinal);
        var guard = new RenderGuard(Limits.MaxOutputLength, maxTime, MaxRenderAllocation);
        foreach (var (field, source) in Parts(content))
        {
            if (!TryParse(source, field, out var template, out var syntax))
            {
                return new TemplateRenderResult(null, [syntax]);
            }

            var context = new TemplateContext(Options)
            {
                CultureInfo = CultureInfo.InvariantCulture,
                TimeZone = TimeZoneInfo.Utc,
                Now = () => settings.RenderTime,
                Captured = (_, value, _) => new ValueTask<FluidValue>(guard.Spend(value)),
                Assigned = (_, value, _) => new ValueTask<FluidValue>(guard.Spend(value)),
            };
            context.AmbientValues[LanguageKey] = settings.Language;
            context.AmbientValues[DecimalsKey] = DocumentDecimalsOf(model);
            context.AmbientValues[GuardKey] = guard;
            context.SetValue("document", model);
            context.SetValue("render", render);
            using var writer = new LimitedWriter(guard);
            try
            {
                RenderSync(template, writer, context);
            }
            catch (RenderLimitException e)
            {
                return Limit(field, $"The {field} {e.Message}");
            }
#pragma warning disable CA1031 // Any failure of a template, even running out of memory, is the template's problem, never the caller's.
            catch (Exception e)
#pragma warning restore CA1031
            {
                return Limit(field, string.Create(
                    CultureInfo.InvariantCulture,
                    $"The {field} exceeds a template limit ({Limits.MaxSteps} steps, recursion {Limits.MaxRecursion}, {Limits.MaxOutputLength} characters, {MaxRenderTime.TotalSeconds} s): {e.Message}"));
            }

            outputs[field] = writer.ToString();
        }

        var css = content.Css ?? "";
        var page = Page(settings.Language, css, outputs["body"], withFonts: true);
        var header = outputs.TryGetValue("header", out var h) ? Page(settings.Language, css, h, withFonts: false) : null;
        var footer = outputs.TryGetValue("footer", out var f) ? Page(settings.Language, css, f, withFonts: false) : null;
        return new TemplateRenderResult(new RenderedHtml(page, header, footer, DocumentFonts.Assets), []);
    }

    /// <summary>The longest a render may take (wall clock), besides the step, recursion and output limits.</summary>
    public static TimeSpan MaxRenderTime { get; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The most memory a render may allocate (256 MiB), counted on the render's own thread
    /// (<see cref="GC.GetAllocatedBytesForCurrentThread"/>) wherever the clock is checked: writes, assigns, filters
    /// and comparison operators. Bounds work such as sorting long lists in loops, which prints nothing.
    /// </summary>
    public const long MaxRenderAllocation = 256L * 1024 * 1024;

    /// <summary>
    /// The policy of every page: no scripts, no network, no frames, no base URL; inline styles, the shipped fonts (as
    /// local files next to the page) and inline images only. A template can therefore not make the PDF renderer fetch
    /// anything.
    /// </summary>
    public const string ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; font-src file: data:; img-src data:; base-uri 'none'";

    /// <summary>The precision of the document's currency: what <c>money</c> prints without an argument.</summary>
    private static int DocumentDecimalsOf(IDocumentModel model) => model switch
    {
        SalesInvoiceDocument invoice => invoice.CurrencyDecimals,
        SalesCreditMemoDocument memo => memo.CurrencyDecimals,
        _ => 2,
    };

    /// <summary>
    /// Runs template work on its own thread with a <see cref="TemplateStack"/> stack. Returns null when it did not
    /// finish within <paramref name="wait"/> (the thread is left to stop at its own time limit). Exceptions are rethrown.
    /// </summary>
    private static T? OnTemplateThread<T>(Func<T> work, TimeSpan? wait)
        where T : class
    {
        T? result = null;
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? failure = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    result = work();
                }
#pragma warning disable CA1031 // Rethrown on the calling thread.
                catch (Exception e)
#pragma warning restore CA1031
                {
                    failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e);
                }
            },
            TemplateStack)
        {
            IsBackground = true,
            Name = "newday-template",
        };
        thread.Start();
        if (!thread.Join(wait ?? Timeout.InfiniteTimeSpan))
        {
            return null;
        }

        failure?.Throw();
        return result;
    }

    private static TypedError TooSlow(string field) => new(
        DocumentErrors.TemplateLimitExceeded,
        string.Create(CultureInfo.InvariantCulture, $"The {field} takes longer than {MaxRenderTime.TotalSeconds} s to render."),
        field,
        "template-limits");

    /// <summary>
    /// The parser, with every comparison operator (<c>==</c>, <c>contains</c>, ...) wrapped so it checks the render's
    /// clock: a comparison on long text in a loop prints nothing and would otherwise never look at the time.
    /// </summary>
    private static FluidParser CreateParser()
    {
        var parser = new FluidParser();
        foreach (var name in parser.RegisteredOperators.Keys.ToArray())
        {
            var original = parser.RegisteredOperators[name];
            parser.RegisteredOperators[name] = (left, right) => new TimedExpression(original(left, right));
        }

        return parser;
    }

    /// <summary>An expression that checks the render's clock before it is evaluated.</summary>
    /// <param name="inner">The expression.</param>
    internal sealed class TimedExpression(Expression inner) : Expression
    {
        /// <summary>The wrapped expression.</summary>
        public Expression Inner { get; } = inner;

        /// <inheritdoc />
        public override ValueTask<FluidValue> EvaluateAsync(TemplateContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            if (context.AmbientValues.TryGetValue(GuardKey, out var guard) && guard is RenderGuard g)
            {
                g.CheckTime();
            }

            return Inner.EvaluateAsync(context);
        }
    }

    /// <summary>The model type of a document type's data contract, or null for an unknown type.</summary>
    /// <param name="documentType">The document type.</param>
    internal static Type? ModelTypeOf(string documentType) => documentType switch
    {
        DocumentTypes.SalesInvoice => typeof(SalesInvoiceDocument),
        DocumentTypes.SalesCreditMemo => typeof(SalesCreditMemoDocument),
        _ => null,
    };

    /// <summary>Renders synchronously: the model is in memory and there is no file provider, so nothing awaits real I/O.</summary>
    private static void RenderSync(IFluidTemplate template, TextWriter writer, TemplateContext context)
    {
        var pending = template.RenderAsync(writer, Encoder, context);
        if (!pending.IsCompletedSuccessfully)
        {
            pending.AsTask().GetAwaiter().GetResult();
        }
    }

    private static TemplateRenderResult Limit(string field, string message) =>
        new(null, [new TypedError(DocumentErrors.TemplateLimitExceeded, message, field, "template-limits")]);

    private static IEnumerable<(string Field, string Source)> Parts(TemplateContent content)
    {
        yield return ("body", content.Body ?? "");
        if (content.Header is not null)
        {
            yield return ("header", content.Header);
        }

        if (content.Footer is not null)
        {
            yield return ("footer", content.Footer);
        }
    }

    private static bool TryParse(string source, string field, out IFluidTemplate template, out TypedError error)
    {
        if (Parser.TryParse(source, out template, out var message))
        {
            error = null!;
            return true;
        }

        error = new TypedError(DocumentErrors.TemplateSyntax, $"Liquid syntax error in the {field}: {message}", field, "liquid-syntax");
        return false;
    }

    /// <summary>A complete HTML document around a rendered part, with the style sheet and (for the page) the embedded fonts.</summary>
    private static string Page(string language, string css, string body, bool withFonts)
    {
        var html = new StringBuilder(body.Length + css.Length + 1024);
        html.Append("<!DOCTYPE html>\n<html lang=\"").Append(Encoder.Encode(language)).Append("\">\n<head>\n<meta http-equiv=\"Content-Security-Policy\" content=\"").Append(ContentSecurityPolicy).Append("\">\n<meta charset=\"utf-8\">\n<style>\n");
        if (withFonts)
        {
            foreach (var font in DocumentFonts.Faces)
            {
                html.Append(CultureInfo.InvariantCulture, $"@font-face {{ font-family: '{DocumentFonts.Family}'; src: url('{font.FileName}') format('truetype'); font-weight: {font.Weight}; font-style: normal; }}\n");
            }
        }

        html.Append(CultureInfo.InvariantCulture, $"html, body {{ font-family: '{DocumentFonts.Family}', sans-serif; }}\n");
        html.Append(css);
        if (css.Length > 0 && css[^1] != '\n')
        {
            html.Append('\n');
        }

        html.Append("</style>\n</head>\n<body>\n").Append(body);
        if (body.Length > 0 && body[^1] != '\n')
        {
            html.Append('\n');
        }

        html.Append("</body>\n</html>\n");
        return html.ToString();
    }

    private static TemplateOptions CreateOptions()
    {
        var options = new TemplateOptions
        {
            MaxSteps = Limits.MaxSteps,
            MaxRecursion = Limits.MaxRecursion,
            CultureInfo = CultureInfo.InvariantCulture,
            TimeZone = TimeZoneInfo.Utc,
        };
        options.MemberAccessStrategy.MemberNameStrategy = MemberNameStrategies.SnakeCase;
        foreach (var type in TemplateContractCheck.ObjectTypes(typeof(SalesInvoiceDocument), typeof(SalesCreditMemoDocument), typeof(RenderValues)))
        {
            options.MemberAccessStrategy.Register(type);
        }

        options.ValueConverters.Add(value => value switch
        {
            DateOnly date => new DateTimeValue(new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)),
            Guid id => new StringValue(id.ToString("D")),
            Enum e => new StringValue(e.ToString()),
            _ => null,
        });
        options.Filters.AddFilter("money", (input, arguments, context) =>
        {
            if (input.IsNil())
            {
                return NilValue.Instance;
            }

            // The document currency's precision, or the decimals given (e.g. document.base_currency_decimals).
            var decimals = arguments.At(0) is { } d && !d.IsNil()
                ? (int)d.ToNumberValue()
                : context.AmbientValues.TryGetValue(DecimalsKey, out var precision) && precision is int p ? p : 2;
            return new StringValue(DocumentFormatting.Money(input.ToNumberValue(), LanguageOf(context), Math.Clamp(decimals, 0, 10)));
        });
        options.Filters.AddFilter("number", (input, _, context) =>
            input.IsNil() ? NilValue.Instance : new StringValue(DocumentFormatting.Number(input.ToNumberValue(), LanguageOf(context))));
        options.Filters.AddFilter("price", (input, _, context) =>
            input.IsNil() ? NilValue.Instance : new StringValue(DocumentFormatting.Price(input.ToNumberValue(), LanguageOf(context))));
        options.Filters.AddFilter("quantity", (input, _, context) =>
            input.IsNil() ? NilValue.Instance : new StringValue(DocumentFormatting.Quantity(input.ToNumberValue(), LanguageOf(context))));
        options.Filters.AddFilter("percent", (input, _, context) =>
            input.IsNil() ? NilValue.Instance : new StringValue(DocumentFormatting.Percent(input.ToNumberValue(), LanguageOf(context))));
        options.Filters.AddFilter("date", (input, _, context) => input.ToObjectValue() switch
        {
            // The date in the value's own offset: render.time carries the company's (InZone), a DateOnly is midnight +00:00.
            DateTimeOffset at => new StringValue(DocumentFormatting.Date(DateOnly.FromDateTime(at.DateTime), LanguageOf(context))),
            DateTime at => new StringValue(DocumentFormatting.Date(DateOnly.FromDateTime(at), LanguageOf(context))),
            _ => NilValue.Instance,
        });
        return options;
    }

    /// <summary>
    /// <paramref name="at"/> in <paramref name="timeZone"/>'s offset at that instant (the same instant); in UTC when the
    /// zone is null, blank or unknown (<see cref="CompanyTime.Find"/>), so its date is <see cref="CompanyTime.Today"/>.
    /// </summary>
    internal static DateTimeOffset InZone(DateTimeOffset at, string? timeZone) =>
        CompanyTime.Find(timeZone) is { } zone ? TimeZoneInfo.ConvertTime(at, zone) : at.ToUniversalTime();

    private static string LanguageOf(TemplateContext context)
    {
        // Every filter call checks the clock: a template cannot run past the render time limit.
        if (context.AmbientValues.TryGetValue(GuardKey, out var guard) && guard is RenderGuard g)
        {
            g.CheckTime();
        }

        return LanguageOfCore(context);
    }

    private static string LanguageOfCore(TemplateContext context) =>
        context.AmbientValues.TryGetValue(LanguageKey, out var language) && language is string text ? text : DocumentLanguages.En;

    /// <summary>A writer that spends the render's output budget and checks its clock on every write.</summary>
    private sealed class LimitedWriter(RenderGuard guard) : StringWriter(CultureInfo.InvariantCulture)
    {
        public override void Write(char value)
        {
            guard.Spend(1);
            base.Write(value);
        }

        public override void Write(char[] buffer, int index, int count)
        {
            guard.Spend(count);
            base.Write(buffer, index, count);
        }

        public override void Write(ReadOnlySpan<char> buffer)
        {
            guard.Spend(buffer.Length);
            base.Write(buffer);
        }

        public override void Write(string? value)
        {
            guard.Spend(value?.Length ?? 0);
            base.Write(value);
        }
    }

    /// <summary>
    /// The output budget and the clock of one render (page, header and footer together). Captured and assigned text
    /// spends the budget too, so text built up in variables counts like printed text.
    /// </summary>
    private sealed class RenderGuard(int budget, TimeSpan time, long allocation)
    {
        private readonly long _deadline = System.Diagnostics.Stopwatch.GetTimestamp() + (long)(time.TotalSeconds * System.Diagnostics.Stopwatch.Frequency);

        // Created on the render's thread, which does all of the render's work: its allocations are the render's.
        private readonly long _allocatedAtStart = GC.GetAllocatedBytesForCurrentThread();
        private long _spent;

        public FluidValue Spend(FluidValue value)
        {
            if (value is StringValue text)
            {
                Spend(text.ToStringValue().Length);
            }
            else
            {
                CheckTime();
            }

            return value;
        }

        public void Spend(int count)
        {
            _spent += count;
            if (_spent > budget)
            {
                throw new RenderLimitException(string.Create(CultureInfo.InvariantCulture, $"writes more than {budget} characters (printed, captured and assigned)."));
            }

            CheckTime();
        }

        /// <summary>Stops the render past its time or its allocation budget.</summary>
        public void CheckTime()
        {
            if (System.Diagnostics.Stopwatch.GetTimestamp() > _deadline)
            {
                throw new RenderLimitException(string.Create(CultureInfo.InvariantCulture, $"takes longer than {time.TotalSeconds} s to render."));
            }

            if (GC.GetAllocatedBytesForCurrentThread() - _allocatedAtStart > allocation)
            {
                throw new RenderLimitException(string.Create(CultureInfo.InvariantCulture, $"allocates more than {allocation / (1024 * 1024)} MB to render."));
            }
        }
    }

    private sealed class RenderLimitException(string message) : Exception(message)
    {
    }
}

/// <summary>What templates see as <c>render.*</c>.</summary>
/// <param name="Language"><c>render.language</c>.</param>
/// <param name="Time"><c>render.time</c>.</param>
/// <param name="IsDraft"><c>render.is_draft</c>.</param>
/// <param name="TemplateCode"><c>render.template_code</c>.</param>
/// <param name="TemplateVersion"><c>render.template_version</c>.</param>
internal sealed record RenderValues(string Language, DateTimeOffset Time, bool IsDraft, string? TemplateCode, long? TemplateVersion);

/// <summary>
/// The fixed number and date formats of the template filters, per language. Not taken from the operating system's
/// culture data, so output is the same on every machine. Amounts are rounded half away from zero.
/// <list type="bullet">
/// <item><c>et</c>: group separator U+00A0, decimal comma; dates <c>dd.MM.yyyy</c>.</item>
/// <item><c>en</c>: group separator ',', decimal point; dates <c>d MMM yyyy</c> with English month abbreviations.</item>
/// </list>
/// </summary>
public static class DocumentFormatting
{
    private const char Nbsp = ' ';

    private static readonly string[] EnglishMonths = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

    /// <summary>An amount with exactly <paramref name="decimals"/> decimals and group separators: et <c>1 234,50</c>, en <c>1,234.50</c>.</summary>
    /// <param name="amount">The amount.</param>
    /// <param name="language">The language.</param>
    /// <param name="decimals">Decimals, default 2.</param>
    public static string Money(decimal amount, string language, int decimals = 2)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(decimals);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(decimals, 10);
        var rounded = Math.Round(amount, decimals, MidpointRounding.AwayFromZero);
        return Localize(Invariant(rounded, decimals, group: true), language);
    }

    /// <summary>A number with group separators and its significant decimals only: et <c>1 234,5</c>, en <c>1,234.5</c>.</summary>
    /// <param name="value">The number.</param>
    /// <param name="language">The language.</param>
    public static string Number(decimal value, string language) => Localize(Invariant(value, Scale(value), group: true), language);

    /// <summary>A unit price: at least 2 and at most 6 decimals (its significant ones), with group separators: et <c>100,00</c>, <c>19,9999</c>; en <c>1,234.50</c>.</summary>
    /// <param name="value">The price.</param>
    /// <param name="language">The language.</param>
    public static string Price(decimal value, string language)
    {
        var rounded = Math.Round(value, 6, MidpointRounding.AwayFromZero);
        return Localize(Invariant(rounded, Math.Max(2, Scale(rounded)), group: true), language);
    }

    /// <summary>A quantity: up to 6 decimals, trailing zeros dropped, no group separator below 10,000 (et <c>1,5</c>, en <c>1.5</c>, both <c>3</c>).</summary>
    /// <param name="value">The quantity.</param>
    /// <param name="language">The language.</param>
    public static string Quantity(decimal value, string language)
    {
        var rounded = Math.Round(value, 6, MidpointRounding.AwayFromZero);
        return Localize(Invariant(rounded, Scale(rounded), group: Math.Abs(rounded) >= 10_000m), language);
    }

    /// <summary>A percentage: significant decimals only, then '%' with no space (<c>24%</c>; et <c>9,5%</c>, en <c>9.5%</c>).</summary>
    /// <param name="value">The percentage.</param>
    /// <param name="language">The language.</param>
    public static string Percent(decimal value, string language) => Localize(Invariant(value, Scale(value), group: false), language) + "%";

    /// <summary>A date: et <c>05.11.2026</c>, en <c>5 Nov 2026</c>.</summary>
    /// <param name="date">The date.</param>
    /// <param name="language">The language.</param>
    public static string Date(DateOnly date, string language) => UsesDecimalComma(language)
        ? string.Create(CultureInfo.InvariantCulture, $"{date.Day:00}.{date.Month:00}.{date.Year:0000}")
        : string.Create(CultureInfo.InvariantCulture, $"{date.Day} {EnglishMonths[date.Month - 1]} {date.Year:0000}");

    /// <summary>The number of significant decimals of a value (trailing zeros dropped).</summary>
    private static int Scale(decimal value)
    {
        var normalized = value / 1.000000000000000000000000000000000m;
        return (decimal.GetBits(normalized)[3] >> 16) & 0xFF;
    }

    private static string Invariant(decimal value, int decimals, bool group)
    {
        if (value == 0m)
        {
            value = 0m; // never "-0.00"
        }

        var format = (group ? "N" : "F") + decimals.ToString(CultureInfo.InvariantCulture);
        return value.ToString(format, CultureInfo.InvariantCulture);
    }

    /// <summary>Turns invariant separators (',' groups, '.' decimals) into the language's.</summary>
    private static string Localize(string invariant, string language)
    {
        if (!UsesDecimalComma(language))
        {
            return invariant;
        }

        var chars = invariant.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = chars[i] switch
            {
                ',' => Nbsp,
                '.' => ',',
                var c => c,
            };
        }

        return new string(chars);
    }

    /// <summary>True for the languages written with a decimal comma and day-first numeric dates (<c>et</c>).</summary>
    private static bool UsesDecimalComma(string language) => string.Equals(language, DocumentLanguages.Et, StringComparison.Ordinal);
}

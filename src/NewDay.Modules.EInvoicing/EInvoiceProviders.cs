using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.EInvoicing;

/// <summary>What a format is given to serialize deterministically.</summary>
/// <param name="FileId">The file's id, at most 20 characters (<see cref="EInvoiceOutboundWorker.FileId(TenantId, RecordedEvent)"/>).</param>
/// <param name="FileDate">The file's date: the send request's commit instant as a date in the company's time zone (the UTC date without one).</param>
/// <param name="DocumentId">The id the channel gave the document (<see cref="IEInvoiceChannel.DocumentId"/>), or null for none. A format without a place for it leaves it out.</param>
/// <param name="Test">Whether the file is a test: true for a channel in <c>test</c>, false for <c>live</c>, null for <c>local</c>. A format without a place for it leaves it out.</param>
public sealed record EInvoiceSerializeContext(string FileId, DateOnly FileDate, string? DocumentId = null, bool? Test = null);

/// <summary>What a format read from bytes: the fields, or the problems that stopped it.</summary>
/// <param name="Invoice">The fields, or null when the bytes could not be read.</param>
/// <param name="Problems">The problems; empty when the bytes were read cleanly.</param>
public sealed record EInvoiceParseResult(EInvoice? Invoice, IReadOnlyList<EInvoiceProblem> Problems);

/// <summary>
/// An e-invoice format (spec "How it fits together"): pure and deterministic, no I/O, no clock. Country formats
/// live in localization modules (EN 16931 syntaxes such as UBL in the EU module, national ones in the country's).
/// </summary>
public interface IEInvoiceFormat
{
    /// <summary>The format's stable code, e.g. <c>test-json</c>.</summary>
    string Code { get; }

    /// <summary>The media type of serialized files, e.g. <c>application/xml</c>.</summary>
    string MediaType { get; }

    /// <summary>The file extension with its dot, e.g. <c>.xml</c>.</summary>
    string FileExtension { get; }

    /// <summary>True when <paramref name="content"/> is a document of this format (by its root, never by parsing it fully). Never throws.</summary>
    /// <param name="content">The received bytes.</param>
    bool Recognizes(ReadOnlySpan<byte> content);

    /// <summary>The format's own rules beyond EN 16931, as <see cref="EInvoiceErrors.BusinessRule"/> errors (rule = the format's rule id).</summary>
    /// <param name="invoice">The model.</param>
    IReadOnlyList<TypedError> Validate(EInvoice invoice);

    /// <summary>The model as this format's bytes. The same model and context always give the same bytes.</summary>
    /// <param name="invoice">The model.</param>
    /// <param name="context">The file id and date.</param>
    byte[] Serialize(EInvoice invoice, EInvoiceSerializeContext context);

    /// <summary>
    /// Reads the fields of a document of this format; never throws for bad input. Free text that is not a field the
    /// model carries (notes, payment terms) is dropped (design rule 7).
    /// </summary>
    /// <param name="content">The received bytes.</param>
    EInvoiceParseResult Parse(ReadOnlyMemory<byte> content);
}

/// <summary>What a channel is, for setup checks (the pure part of a channel).</summary>
/// <param name="Code">The channel's stable code.</param>
/// <param name="Formats">The format codes it carries.</param>
/// <param name="Sends">Whether it sends.</param>
/// <param name="Receives">Whether it receives.</param>
public sealed record EInvoiceChannelInfo(string Code, IReadOnlyList<string> Formats, bool Sends, bool Receives)
{
    /// <summary>
    /// The environment of the service behind the channel (<see cref="EInvoiceEnvironments"/>); a send request records it. A server
    /// whose connection names another one does not start (spec e-invoice-channel-seams, decision 11). Every module says it: there
    /// is no default, so a module cannot send to an environment it did not name (review of #971).
    /// </summary>
    public required string Environment { get; init; }

    /// <summary>
    /// Whether a company can be connected to and disconnected from the operator behind the channel
    /// (<see cref="IEInvoiceOnboarding"/>); false unless the module says so (spec e-invoice-channel-seams, decision 24).
    /// </summary>
    public bool Onboards { get; init; }
}

/// <summary>The formats and channels installed modules offer.</summary>
/// <param name="Formats">The formats, in module order.</param>
/// <param name="Channels">The channels, each code once, in the order they were first described; the last description counts (ADR 0066).</param>
public sealed record EInvoiceProviderSet(IReadOnlyList<IEInvoiceFormat> Formats, IReadOnlyList<EInvoiceChannelInfo> Channels)
{
    /// <summary>Nothing installed.</summary>
    public static EInvoiceProviderSet Empty { get; } = new([], []);

    /// <summary>The format with this code, or null.</summary>
    /// <param name="code">The code.</param>
    public IEInvoiceFormat? Format(string code) => Formats.FirstOrDefault(f => string.Equals(f.Code, code, StringComparison.Ordinal));

    /// <summary>The channel with this code, or null.</summary>
    /// <param name="code">The code.</param>
    public EInvoiceChannelInfo? Channel(string code) => Channels.FirstOrDefault(c => string.Equals(c.Code, code, StringComparison.Ordinal));
}

/// <summary>A module that offers e-invoice formats and channels. It calls <see cref="EInvoiceProviders.Register"/> in its <see cref="IModule.Register"/>.</summary>
public interface IEInvoiceProviderSource
{
    /// <summary>The formats this module ships.</summary>
    IReadOnlyList<IEInvoiceFormat> EInvoiceFormats();

    /// <summary>
    /// The channels this module describes (the pure part; the I/O part is a host service). A description of a channel an earlier
    /// module describes replaces that one, so a module that connects it can name its environment, which it may learn in its
    /// <c>AddServices</c>; after that the descriptions no longer change (ADR 0066).
    /// </summary>
    IReadOnlyList<EInvoiceChannelInfo> EInvoiceChannels();
}

/// <summary>The request of the <see cref="EInvoiceProviders.Slot"/>: there is nothing to ask but "what is installed".</summary>
public sealed record EInvoiceProvidersRequest
{
    /// <summary>The only request.</summary>
    public static EInvoiceProvidersRequest All { get; } = new();
}

/// <summary>How formats and channels are offered: one list per module, seen by handlers and workers alike.</summary>
public static class EInvoiceProviders
{
    /// <summary>The chained slot <c>e-invoicing.providers</c>: each module adds its formats and channels to the set.</summary>
    public static readonly ProviderSlot<EInvoiceProvidersRequest, EInvoiceProviderSet> Slot =
        ProviderSlot.Chained<EInvoiceProvidersRequest, EInvoiceProviderSet>("e-invoicing.providers", _ => EInvoiceProviderSet.Empty);

    /// <summary>Offers <paramref name="source"/>'s formats and channels to handlers through <see cref="Slot"/>.</summary>
    /// <param name="builder">The module's builder.</param>
    /// <param name="source">The module.</param>
    public static IModuleBuilder Register(IModuleBuilder builder, IEInvoiceProviderSource source)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(source);
        return builder.Provide(Slot, new SourceProvider(source));
    }

    /// <summary>The formats and channels of the modules that implement <see cref="IEInvoiceProviderSource"/>, in module order, for workers.</summary>
    /// <param name="modules">The installed modules.</param>
    public static EInvoiceProviderSet Of(IEnumerable<IModule> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        return modules.OfType<IEInvoiceProviderSource>().Aggregate(EInvoiceProviderSet.Empty, Add);
    }

    /// <summary>
    /// The set with <paramref name="source"/>'s formats and channels added after the ones before. A description of a channel that
    /// is there already replaces the earlier one in its place (ADR 0066): the module that connects a channel names its environment.
    /// </summary>
    private static EInvoiceProviderSet Add(EInvoiceProviderSet set, IEInvoiceProviderSource source)
    {
        var channels = set.Channels.ToList();
        foreach (var channel in source.EInvoiceChannels())
        {
            var earlier = channels.FindIndex(c => string.Equals(c.Code, channel.Code, StringComparison.Ordinal));
            if (earlier < 0)
            {
                channels.Add(channel);
            }
            else
            {
                channels[earlier] = channel;
            }
        }

        return new([.. set.Formats, .. source.EInvoiceFormats()], channels);
    }

    /// <summary>One module's step of <see cref="Slot"/>.</summary>
    private sealed class SourceProvider(IEInvoiceProviderSource source) : IChainedProvider<EInvoiceProvidersRequest, EInvoiceProviderSet>
    {
        public EInvoiceProviderSet Provide(EInvoiceProvidersRequest request, EInvoiceProviderSet previous, IReadContext reads) => Add(previous ?? EInvoiceProviderSet.Empty, source);
    }
}

/// <summary>A tax category as the VAT-code slot is asked about it.</summary>
/// <param name="TaxCategory">The tax category code, e.g. <c>STANDARD</c>.</param>
/// <param name="Treatment">Its treatment.</param>
/// <param name="Rate">The rate used, in percent.</param>
public sealed record EInvoiceVatCodeRequest(string TaxCategory, TaxTreatment Treatment, decimal Rate);

/// <summary>The EN 16931 VAT category code of a tax category and its exemption reason code.</summary>
/// <param name="Code">The UNCL5305 code: S, Z, E, AE, K, G or O.</param>
/// <param name="ExemptionReasonCode">The VATEX code (BT-121), or null.</param>
public sealed record EInvoiceVatCode(string Code, string? ExemptionReasonCode);

/// <summary>A party as the electronic-address slot is asked about it.</summary>
/// <param name="CountryCode">The party's country.</param>
/// <param name="RegistrationNumber">Its registration number, or null.</param>
/// <param name="VatNumber">Its VAT number, or null.</param>
public sealed record EInvoiceElectronicAddressRequest(string CountryCode, string? RegistrationNumber, string? VatNumber);

/// <summary>A received line's VAT as the purchase tax category slot is asked about it.</summary>
/// <param name="VatCode">The UNCL5305 code.</param>
/// <param name="Rate">The rate in percent.</param>
public sealed record EInvoicePurchaseTaxCategoryRequest(string VatCode, decimal Rate);

/// <summary>The country data the core asks localization modules for (spec §2, N9, N11, N72). All chained and pure.</summary>
public static class EInvoiceSlots
{
    /// <summary>
    /// <c>e-invoicing.vat-code</c>: the VAT category code of a tax category. Initial value by treatment: normal → S (0% → Z),
    /// reverse charge → AE with VATEX-EU-AE, zero-rated → Z, exempt → E, outside scope → O with VATEX-EU-O.
    /// </summary>
    public static readonly ProviderSlot<EInvoiceVatCodeRequest, EInvoiceVatCode> VatCode =
        ProviderSlot.Chained<EInvoiceVatCodeRequest, EInvoiceVatCode>("e-invoicing.vat-code", DefaultVatCode);

    /// <summary><c>e-invoicing.electronic-address</c>: a party's electronic address; null initially.</summary>
    public static readonly ProviderSlot<EInvoiceElectronicAddressRequest, EInvoiceElectronicAddress?> ElectronicAddress =
        ProviderSlot.Chained<EInvoiceElectronicAddressRequest, EInvoiceElectronicAddress?>("e-invoicing.electronic-address", _ => null);

    /// <summary><c>e-invoicing.purchase-tax-category</c>: the tax category to suggest for a received line; null initially.</summary>
    public static readonly ProviderSlot<EInvoicePurchaseTaxCategoryRequest, string?> PurchaseTaxCategory =
        ProviderSlot.Chained<EInvoicePurchaseTaxCategoryRequest, string?>("e-invoicing.purchase-tax-category", _ => null);

    /// <summary>The core's VAT code of a treatment (the initial value of <see cref="VatCode"/>).</summary>
    /// <param name="request">The tax category.</param>
    public static EInvoiceVatCode DefaultVatCode(EInvoiceVatCodeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Treatment switch
        {
            TaxTreatment.Normal => new(request.Rate == 0m ? "Z" : "S", null),
            TaxTreatment.ReverseCharge => new("AE", "VATEX-EU-AE"),
            TaxTreatment.ZeroRated => new("Z", null),
            TaxTreatment.Exempt => new("E", null),
            TaxTreatment.OutsideScope => new("O", "VATEX-EU-O"),
            _ => new("S", null),
        };
    }
}

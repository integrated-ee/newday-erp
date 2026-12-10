using System.Globalization;
using System.Text;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Banking.Tests.BankTestData;

namespace NewDay.Modules.Banking.Tests.ProposalRules;

/// <summary>
/// BER100's worlds (docs/specs/bank-entry-rules.md, Invariants): a G-BANK-like company built from a seed by ordinary
/// commands only, then two or three statements imported one after the other with a few commands between them. The world
/// runs today's import as a black box: the generator never looks at a proposal to decide what to do next, so the same
/// seed gives the same commands whatever the import proposes.
/// <para>
/// What the spec requires the generator to produce, and where:
/// <list type="bullet">
/// <item>remittance texts whose first valid token finds nothing and a later one does: <see cref="LineKind.RemitMissThenHit"/>, in every world's first statement;</item>
/// <item>references naming items of two parties: a <see cref="GoldenItemsModule"/> item of another customer with a sales invoice's reference, quoted by <see cref="LineKind.TwoPartyReference"/> in every world's first statement;</item>
/// <item>vendors sharing an IBAN: W shares V's IBAN A in about 60 % of worlds, and a debit to A is in every first statement;</item>
/// <item>payments that fit except for one fact: <see cref="LineKind.E2eNearFit"/> (amount, date, account, currency, reversed, already linked);</item>
/// <item>more than 20 distinct tokens: <see cref="LineKind.RemitOver20"/>, with the finding token before or after the 20th.</item>
/// </list>
/// Command ids are drawn from the seed too, so every stream id is the same in every run.
/// </para>
/// </summary>
internal sealed class BankWorld
{
    public static readonly Guid CustomerE = new("00000000-0000-4000-8000-00000000b0c3");
    public static readonly Guid VendorX = new("00000000-0000-4000-8000-00000000b0e3");

    public const string CustomerEName = "Gamma OÜ";
    public const string VendorXName = "Kolmas Tarnija OÜ";

    /// <summary>The kinds of statement line the generator makes.</summary>
    public enum LineKind
    {
        StructuredRef,
        StructuredInvalid,
        TwoPartyReference,
        RemitSimple,
        RemitMissThenHit,
        RemitOver20,
        StructuredAndRemit,
        E2eFit,
        E2eNearFit,
        IbanDebit,
        E2eAndIban,
        Fee,
        CreditWithIban,
        DebitWithReference,
        E2eReceived,
        CreditWithE2e,
        DuplicateBankRef,
    }

    /// <summary>One import of the world: its command and what the kernel answered.</summary>
    public sealed record Import(int Index, ImportBankStatement Command, ExecutionResult Result, IReadOnlyList<LineKind> Kinds);

    private sealed record SalesDoc(string No, Guid Customer, string Currency, string? Reference);

    private sealed record PurchaseDoc(string No, Guid Vendor, string Currency, decimal Amount);

    private sealed record MadePayment(string No, Guid Vendor, decimal Amount, DateOnly Date, string Gl, string? Currency, decimal? BankAmount, bool Reversed);

    private static readonly string[] Words = ["Arve", "arve", "ref", "viide", "nr", "makse", "INV", "tasumine", "aitäh", "Order", "tellimus", "x", "SI", "PI"];

    private static readonly string[] Separators = [" ", ", ", " ", ". ", "/", "; ", " - ", ":"];

    private readonly Random _rng;
    private readonly List<SalesDoc> _sales = [];
    private readonly List<SalesDoc> _extra = [];
    private readonly List<PurchaseDoc> _purchases = [];
    private readonly List<MadePayment> _made = [];
    private readonly List<string> _received = [];
    private readonly List<string> _bankRefs = [];
    private readonly Dictionary<Guid, string> _inEffect = [];
    private int _nextExtra = 1;
    private int _nextVendorInvoice = 1;

    private BankWorld(int seed)
    {
        Seed = seed;
        _rng = new Random(seed);
        Kernel = new InMemoryKernel(ModuleCatalog.Build([.. AllModules(), new GoldenItemsModule()]));
    }

    public int Seed { get; }

    public InMemoryKernel Kernel { get; }

    /// <summary>True when the company's reference scheme is RF (else EE-731 from the pack).</summary>
    public bool Rf { get; private set; }

    /// <summary>True when W has V's IBAN A in effect.</summary>
    public bool SharedIban { get; private set; }

    /// <summary>The vendors' IBANs in effect (a vendor without one is left out).</summary>
    public IReadOnlyDictionary<Guid, string> InEffect => _inEffect;

    public IReadOnlyList<Import> Imports => _imports;

    private readonly List<Import> _imports = [];

    /// <summary>The modules of a world: the bank givens' and <see cref="GoldenItemsModule"/>.</summary>
    public static IModule[] Modules() => [.. AllModules(), new GoldenItemsModule()];

    /// <summary>Builds the world of <paramref name="seed"/> and runs its imports.</summary>
    public static BankWorld Run(int seed)
    {
        var world = new BankWorld(seed);
        world.Build();
        world.RunStatements();
        return world;
    }

    // --- ids and commands ---------------------------------------------------------------------------

    private Guid NextId()
    {
        Span<byte> b = stackalloc byte[16];
        _rng.NextBytes(b);
        b[7] = (byte)((b[7] & 0x0F) | 0x40);
        b[8] = (byte)((b[8] & 0x3F) | 0x80);
        return new Guid(b);
    }

    private ExecutionResult Must(CommandContext context, Command command)
    {
        var result = Kernel.Execute(context, CommandPlan.Of(command with { CommandId = NextId() }));
        Assert.True(result.Committed && result.Succeeded, $"Seed {Seed}: the generator's {command.GetType().Name} was refused: {Json(result.Errors)}");
        return result;
    }

    private ExecutionResult Try(CommandContext context, Command command) =>
        Kernel.Execute(context, CommandPlan.Of(command with { CommandId = NextId() }));

    private static string NumberOf(ExecutionResult result, string prefix) =>
        result.Numbers.Select(n => n.Value).First(v => v.StartsWith(prefix, StringComparison.Ordinal));

    private bool Chance(double p) => _rng.NextDouble() < p;

    private T Pick<T>(IReadOnlyList<T> items) => items[_rng.Next(items.Count)];

    private decimal Money(int min, int max) => _rng.Next(min * 100, max * 100) / 100m;

    private DateOnly Day() => new(2026, 11, _rng.Next(1, 31));

    // --- the company --------------------------------------------------------------------------------

    private void Build()
    {
        Must(P, NewCompany());
        Must(P, ApplyPack());
        if (Chance(0.3))
        {
            Rf = true;
            Must(P, new SetPaymentSetup(Guid.Empty, ReferenceScheme: PaymentReferences.Rf));
        }

        Must(P, new CreateCurrency(Guid.Empty, Usd, "US dollar", 2));
        Must(P, new SetExchangeRate(Guid.Empty, Usd, Nov1, 0.92m));
        Must(P, new SetExchangeRate(Guid.Empty, Usd, Nov20, 0.95m));
        Must(P, NewLhv());
        Must(P, NewCustomer());
        Must(P, NewCustomer(CustomerD, CustomerDName));
        Must(P, NewCustomer(CustomerE, CustomerEName));
        Must(P, NewVendor());
        Must(P, NewVendor(VendorW, VendorWName));
        Must(P, NewVendor(VendorX, VendorXName));

        Confirm(VendorV, IbanA);
        SharedIban = Chance(0.6);
        Confirm(VendorW, SharedIban ? IbanA : IbanB);
        var pending = Chance(0.5) ? IbanB : IbanC;
        Must(AgentForP, new RequestVendorBankAccountChange(Guid.Empty, VendorX, [new VendorBankAccount(pending)]));

        SalesInvoices();
        ExtraItems();
        PurchaseInvoices();
        PaymentsMade();
        _received.Add(NumberOf(Must(P, Receive(Money(20, 200))), "PR-"));
    }

    private void Confirm(Guid vendor, string iban)
    {
        Must(P, new SetVendorCallbackPhone(Guid.Empty, vendor, CallbackPhoneAsTyped));
        Must(Q, new RequestVendorBankAccountChange(Guid.Empty, vendor, [new VendorBankAccount(iban, iban == IbanA ? BicA : null)]));
        var version = Vendor(Kernel, vendor).Version;
        Must(P, new RecordVendorBankAccountCallback(Guid.Empty, vendor, version, CallbackPhone, new DateTimeOffset(2026, 11, 20, 9, 15, 0, TimeSpan.Zero), CallbackOutcome.Confirmed, "Mari"));
        Must(R, new ConfirmVendorBankAccountChange(Guid.Empty, vendor, version));
        _inEffect[vendor] = iban;
    }

    private static readonly Guid[] Customers = [CustomerC, CustomerD, CustomerE];

    private static string NameOf(Guid customer) => customer == CustomerC ? CustomerName : customer == CustomerD ? CustomerDName : CustomerEName;

    private void SalesInvoices()
    {
        var count = _rng.Next(4, 9);
        for (var i = 0; i < count; i++)
        {
            var customer = Pick(Customers);
            var currency = Chance(0.2) ? Usd : null;
            var result = Must(P, new PostSalesInvoice(Guid.Empty, customer, Nov5, [Line(1m, Money(10, 500))], Currency: currency));
            var no = NumberOf(result, "SI-");
            _sales.Add(new SalesDoc(no, customer, currency ?? Eur, Item(Kernel, no).Item.PaymentReference));
        }

        foreach (var doc in _sales.ToArray())
        {
            var roll = _rng.NextDouble();
            var remaining = Item(Kernel, doc.No).Remaining;
            if (roll < 0.15)
            {
                _received.Add(NumberOf(Must(P, Receive(remaining, customerId: doc.Customer, currency: doc.Currency == Usd ? Usd : null, applications: Apply(doc.No))), "PR-"));
            }
            else if (roll < 0.3)
            {
                var part = decimal.Round(remaining / 2, 2);
                Must(P, Receive(part, customerId: doc.Customer, currency: doc.Currency == Usd ? Usd : null, applications: Apply(doc.No, part)));
            }
            else if (roll < 0.4)
            {
                Must(P, new PostSalesCreditMemo(Guid.Empty, doc.No, Nov5));
            }
        }
    }

    private void ExtraItems()
    {
        var count = _rng.Next(1, 4);
        for (var i = 0; i < count; i++)
        {
            var withReference = _sales.Where(s => s.Reference is not null).ToArray();
            var target = Pick(withReference);
            var others = Customers.Where(c => c != target.Customer).ToArray();
            var customer = i == 0 || Chance(0.8) ? Pick(others) : target.Customer;
            var no = "GX-" + _nextExtra++.ToString(CultureInfo.InvariantCulture);
            var currency = Chance(0.15) ? Usd : Eur;
            Must(P, new OpenGoldenItem(Guid.Empty, no, customer, NameOf(customer), currency, Money(10, 400), target.Reference!));
            _extra.Add(new SalesDoc(no, customer, currency, target.Reference));
        }

        // An item with a reference of its own that is valid under neither scheme: only a structured reference finds it.
        var odd = "GX-" + _nextExtra++.ToString(CultureInfo.InvariantCulture);
        var oddReference = "77" + _rng.Next(100, 999).ToString(CultureInfo.InvariantCulture);
        var oddCustomer = Pick(Customers);
        Must(P, new OpenGoldenItem(Guid.Empty, odd, oddCustomer, NameOf(oddCustomer), Eur, Money(10, 400), oddReference));
        _extra.Add(new SalesDoc(odd, oddCustomer, Eur, oddReference));
    }

    private static readonly Guid[] Vendors = [VendorV, VendorW, VendorX];

    private static readonly decimal[] PurchaseAmounts = [1000.00m, 250.00m, 480.50m, 99.90m, 1000.00m];

    private void PurchaseInvoices()
    {
        var count = _rng.Next(2, 6);
        for (var i = 0; i < count; i++)
        {
            var vendor = Pick(Vendors);
            var amount = Pick(PurchaseAmounts);
            var currency = Chance(0.15) ? Usd : null;
            var vendorInvoiceNo = "VI-" + _nextVendorInvoice++.ToString(CultureInfo.InvariantCulture);
            var result = Must(P, new PostPurchaseInvoice(Guid.Empty, vendor, vendorInvoiceNo, Nov5, Nov5, [new PurchaseLine("Goods", 1m, amount, Purchases, EstonianTaxCategories.Exempt)], Currency: currency));
            var no = NumberOf(result, "PI-");
            _purchases.Add(new PurchaseDoc(no, vendor, currency ?? Eur, amount));
            if (currency is null && Chance(0.15))
            {
                var made = Must(P, Pay(amount / 2, vendorId: vendor, applications: Apply(no, amount / 2)));
                var pm = NumberOf(made, "PM-");
                _made.Add(new MadePayment(pm, vendor, amount / 2, Nov20, BankGl, null, null, false));
            }
        }
    }

    private static readonly decimal[] MadeAmounts = [1000.00m, 250.00m, 75.25m, 480.50m, 1203.10m];

    private static readonly DateOnly[] MadeDates = [new(2026, 11, 19), new(2026, 11, 20), new(2026, 11, 21)];

    private void PaymentsMade()
    {
        var count = _rng.Next(2, 5);
        for (var i = 0; i < count; i++)
        {
            var vendor = Pick(Vendors);
            var amount = Pick(MadeAmounts);
            var date = Pick(MadeDates);
            var gl = Chance(0.15) ? Cash : BankGl;
            var roll = _rng.NextDouble();
            string? currency = null;
            decimal? bankAmount = null;
            if (roll < 0.15)
            {
                currency = Usd;
                bankAmount = decimal.Round(amount * 0.93m, 2);
            }
            else if (roll < 0.22)
            {
                currency = Usd;
            }

            var result = Must(P, new RecordMadePayment(Guid.Empty, vendor, date, gl, amount, currency, null, null, null, bankAmount));
            var no = NumberOf(result, "PM-");
            var reversed = Chance(0.15);
            if (reversed)
            {
                Must(P, new ReversePayment(Guid.Empty, no, Nov21));
            }

            _made.Add(new MadePayment(no, vendor, amount, date, gl, currency, bankAmount, reversed));
        }
    }

    // --- statements ---------------------------------------------------------------------------------

    private void RunStatements()
    {
        var statements = _rng.Next(2, 4);
        ImportBankStatement? previous = null;
        List<(int Line, MadePayment Payment)> fits = [];
        for (var s = 1; s <= statements; s++)
        {
            if (s > 1)
            {
                Between(previous!, fits);
                if (Chance(0.15))
                {
                    // The same statement again: refused today (bank-statement.duplicate), and recorded as such.
                    var again = previous! with { CommandId = NextId() };
                    _imports.Add(new Import(_imports.Count + 1, again, Kernel.Execute(P, CommandPlan.Of(again)), []));
                }
            }

            var kinds = new List<LineKind>();
            if (s == 1)
            {
                kinds.AddRange([LineKind.RemitMissThenHit, LineKind.TwoPartyReference, LineKind.IbanDebit, LineKind.E2eNearFit, LineKind.RemitOver20, LineKind.E2eFit]);
            }

            var more = _rng.Next(3, 9);
            var all = Enum.GetValues<LineKind>();
            for (var i = 0; i < more; i++)
            {
                var kind = Pick(all);
                if (kind == LineKind.DuplicateBankRef && _bankRefs.Count == 0)
                {
                    kind = LineKind.Fee;
                }

                kinds.Add(kind);
            }

            Shuffle(kinds);
            fits = [];
            var lines = new List<BankStatementLine>();
            var statementId = "LHV-W-" + s.ToString(CultureInfo.InvariantCulture);
            for (var i = 0; i < kinds.Count; i++)
            {
                var bankRef = "B" + s.ToString(CultureInfo.InvariantCulture) + "-" + (i + 1).ToString(CultureInfo.InvariantCulture);
                var (line, fit) = MakeLine(kinds[i], bankRef);
                if (line.BankReference is { } used && kinds[i] != LineKind.DuplicateBankRef)
                {
                    _bankRefs.Add(used);
                }

                if (fit is not null)
                {
                    fits.Add((i + 1, fit));
                }

                lines.Add(line);
            }

            var opening = Money(0, 5000);
            var command = new ImportBankStatement(NextId(), Lhv, LhvIban, statementId, Nov1, Nov30, Eur, opening, opening + lines.Sum(l => l.Amount), lines);
            _imports.Add(new Import(_imports.Count + 1, command, Kernel.Execute(P, CommandPlan.Of(command)), kinds));
            previous = command;
        }
    }

    /// <summary>Between two statements: settle an invoice in full, and link a payment to the line of the last statement that fits it.</summary>
    private void Between(ImportBankStatement previous, List<(int Line, MadePayment Payment)> fits)
    {
        if (Chance(0.4))
        {
            var doc = Pick(_sales);
            var remaining = Item(Kernel, doc.No).Remaining;
            if (remaining > 0)
            {
                Must(P, Receive(remaining, customerId: doc.Customer, currency: doc.Currency == Usd ? Usd : null, applications: Apply(doc.No)));
            }
        }

        foreach (var (line, payment) in fits)
        {
            if (Chance(0.5))
            {
                // Its outcome is the payments' and bank's business, not the generator's: deterministic either way.
                Try(P, new MatchBankEntryToPayment(Guid.Empty, EntryId(previous.StatementId, line), payment.No));
            }
        }
    }

    private void Shuffle<T>(List<T> list)
    {
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = _rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }

    private string? Name() => _rng.Next(4) switch
    {
        0 => null,
        1 => CustomerName,
        2 => "Mari Maasikas",
        _ => VendorName,
    };

    private BankStatementLine Credit(decimal amount, string bankRef, string? reference = null, string? remittance = null, string? iban = null, string? e2e = null)
    {
        var date = Day();
        return new BankStatementLine(date, amount, Chance(0.8) ? date : null, bankRef, e2e, Name(), iban ?? (Chance(0.5) ? PayerIban : null), reference, remittance);
    }

    private BankStatementLine Debit(decimal amount, string bankRef, DateOnly? date = null, string? e2e = null, string? iban = null, string? reference = null, string? remittance = null)
    {
        var day = date ?? Day();
        return new BankStatementLine(day, -amount, day, bankRef, e2e, Name(), iban, reference, remittance);
    }

    private decimal OpenOrRandom(string documentNo)
    {
        var remaining = Item(Kernel, documentNo).Remaining;
        return Chance(0.6) && remaining > 0 ? remaining : Money(5, 600);
    }

    /// <summary>A reference as a payer might type it: spaces around or inside, lower case.</summary>
    private string Quoted(string reference) => _rng.Next(5) switch
    {
        0 => " " + reference + " ",
        1 when reference.Length > 2 => reference[..2] + " " + reference[2..],
        2 => reference.ToLowerInvariant(),
        _ => reference,
    };

    /// <summary>A reference valid under the company's scheme or RF that no item carries.</summary>
    private string UnusedValid()
    {
        var body = "N" + _rng.Next(9000, 9999).ToString(CultureInfo.InvariantCulture);
        // RF references are tried in any company; EE-731 ones only where EE-731 is the scheme.
        return Rf || Chance(0.3) ? RfCreditorReference.Scheme.Create(body)! : EstonianReferenceNumber.Scheme.Create(body)!;
    }

    /// <summary>Digits that fail EE-731: a valid number with its check digit moved by one.</summary>
    private string InvalidDigits()
    {
        var valid = EstonianReferenceNumber.Scheme.Create("N" + _rng.Next(100, 99999).ToString(CultureInfo.InvariantCulture))!;
        var wrong = (char)('0' + (((valid[^1] - '0') + 1) % 10));
        return valid[..^1] + wrong;
    }

    private string Noise() => _rng.Next(4) switch
    {
        0 => Pick(Words),
        1 => InvalidDigits(),
        2 => Pick(Words) + _rng.Next(1, 99).ToString(CultureInfo.InvariantCulture),
        _ => _rng.Next(2020, 2030).ToString(CultureInfo.InvariantCulture),
    };

    private string Join(IEnumerable<string> tokens)
    {
        var text = new StringBuilder();
        foreach (var token in tokens)
        {
            if (text.Length > 0)
            {
                text.Append(Pick(Separators));
            }

            text.Append(token);
        }

        return text.ToString();
    }

    private SalesDoc Referenced() => Pick(_sales.Concat(_extra).Where(d => d.Reference is not null).ToArray());

    private string Target(SalesDoc doc) => Chance(0.3) ? doc.Reference!.ToLowerInvariant() : doc.Reference!;

    private (BankStatementLine Line, MadePayment? Fit) MakeLine(LineKind kind, string bankRef)
    {
        switch (kind)
        {
            case LineKind.StructuredRef:
            {
                var doc = Referenced();
                return (Credit(OpenOrRandom(doc.No), bankRef, Quoted(doc.Reference!)), null);
            }

            case LineKind.StructuredInvalid:
                return (Credit(Money(5, 600), bankRef, Chance(0.5) ? InvalidDigits() : UnusedValid()), null);

            case LineKind.TwoPartyReference:
            {
                var shared = _extra.Where(x => _sales.Any(s => s.Reference == x.Reference)).Select(x => x.Reference!).Distinct().ToArray();
                var reference = shared.Length > 0 ? Pick(shared) : Referenced().Reference!;
                var remittance = Chance(0.5);
                return (remittance ? Credit(Money(5, 600), bankRef, remittance: "Arve " + Target(new SalesDoc("", CustomerC, Eur, reference))) : Credit(Money(5, 600), bankRef, Quoted(reference)), null);
            }

            case LineKind.RemitSimple:
            {
                var doc = Referenced();
                return (Credit(OpenOrRandom(doc.No), bankRef, remittance: "Arve " + doc.No + ", viitenumber " + Target(doc)), null);
            }

            case LineKind.RemitMissThenHit:
            {
                var doc = Referenced();
                string[] tokens = [Noise(), UnusedValid(), Noise(), Target(doc), Noise()];
                return (Credit(OpenOrRandom(doc.No), bankRef, remittance: Join(tokens)), null);
            }

            case LineKind.RemitOver20:
            {
                var doc = Referenced();
                var count = _rng.Next(21, 31);
                var tokens = new List<string>();
                var distinct = new HashSet<string>(StringComparer.Ordinal);
                while (distinct.Count < count)
                {
                    var token = Chance(0.15) && tokens.Count > 0 ? Pick(tokens) : "W" + _rng.Next(1, 999).ToString(CultureInfo.InvariantCulture);
                    tokens.Add(token);
                    distinct.Add(token.ToUpperInvariant());
                }

                var at = _rng.Next(0, tokens.Count + 1);
                tokens.Insert(at, Target(doc));
                if (Chance(0.5))
                {
                    tokens.Insert(_rng.Next(0, tokens.Count + 1), UnusedValid());
                }

                return (Credit(OpenOrRandom(doc.No), bankRef, remittance: Join(tokens)), null);
            }

            case LineKind.StructuredAndRemit:
            {
                var first = Chance(0.5) ? Referenced().Reference! : UnusedValid();
                var second = Referenced();
                return (Credit(OpenOrRandom(second.No), bankRef, Quoted(first), Join([Noise(), Target(second)])), null);
            }

            case LineKind.E2eFit:
            {
                var payment = Pick(_made);
                var amount = payment.BankAmount ?? payment.Amount;
                return (Debit(amount, bankRef, payment.Date, payment.No, Chance(0.3) ? IbanA : null), payment);
            }

            case LineKind.E2eNearFit:
            {
                var payment = Pick(_made);
                var amount = payment.BankAmount ?? payment.Amount;
                var date = payment.Date;
                switch (_rng.Next(3))
                {
                    case 0:
                        amount += 0.01m;
                        break;
                    case 1:
                        date = date.AddDays(Chance(0.5) ? 1 : -1);
                        break;
                    default:
                        // The one wrong fact is the payment's own: cash account, USD without bank amount, reversed or linked.
                        break;
                }

                return (Debit(amount, bankRef, date, payment.No), null);
            }

            case LineKind.IbanDebit:
            {
                var iban = _rng.Next(5) switch
                {
                    0 or 1 => IbanA,
                    2 => IbanB,
                    3 => IbanC,
                    _ => PayerIban,
                };
                var open = _purchases.Where(p => p.Currency == Eur).Select(p => -Item(Kernel, p.No).Remaining).Where(a => a > 0).ToArray();
                var amount = open.Length > 0 && Chance(0.7) ? Pick(open) : Pick(PurchaseAmounts);
                return (Debit(amount, bankRef, iban: iban), null);
            }

            case LineKind.E2eAndIban:
            {
                var payment = Pick(_made);
                return (Debit(payment.BankAmount ?? payment.Amount, bankRef, payment.Date, payment.No, Chance(0.5) ? IbanA : IbanB), null);
            }

            case LineKind.Fee:
                return (Debit(Money(1, 10), bankRef, remittance: Chance(0.5) ? "Teenustasu" : null), null);

            case LineKind.CreditWithIban:
                return (Credit(Money(5, 600), bankRef, iban: Chance(0.5) ? IbanA : PayerIban), null);

            case LineKind.DebitWithReference:
            {
                var doc = Referenced();
                return (Debit(Money(5, 600), bankRef, reference: Chance(0.5) ? doc.Reference : null, remittance: "ref " + Target(doc) + " " + UnusedValid()), null);
            }

            case LineKind.E2eReceived:
                return (Debit(Money(5, 300), bankRef, e2e: Pick(_received)), null);

            case LineKind.CreditWithE2e:
            {
                var payment = Pick(_made);
                var doc = Referenced();
                return (Credit(payment.BankAmount ?? payment.Amount, bankRef, remittance: Chance(0.5) ? Target(doc) : null, e2e: payment.No), null);
            }

            case LineKind.DuplicateBankRef:
            {
                var repeated = Pick(_bankRefs);
                return (Chance(0.5) ? Credit(Money(5, 600), repeated, Referenced().Reference) : Debit(Money(5, 600), repeated, iban: IbanA), null);
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
        }
    }
}

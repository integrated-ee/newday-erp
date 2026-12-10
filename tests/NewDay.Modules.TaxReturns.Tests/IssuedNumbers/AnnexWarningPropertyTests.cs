using System.Globalization;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.IssuedNumbers.IssuedNumbersTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.IssuedNumbers;

/// <summary>
/// docs/specs/issued-numbers-and-annex-warnings.md, invariant "No business party is dropped silently" (IN30–IN38), on the
/// core test definition CONF (no localization): for random parties (with and without a matching registration number,
/// natural person or not) and random November sales and purchases, every partner whose net reaches the threshold is
/// either listed in its annex or named by exactly one <c>vat.annex-identifier-missing</c> warning, unless it is a
/// natural person; and filing commits exactly when every warning's key is confirmed (simulate equals commit).
/// </summary>
public sealed class AnnexWarningPropertyTests
{
    private static readonly decimal[] Amounts = [300.00m, 700.00m, 999.99m, 1200.00m];

    /// <summary>
    /// 0: no number; 1: a number that does not match <c>^[0-9]{8}$</c> (distinct per party); 2: a matching one (distinct
    /// per party); 3: a non-matching number shared by every party of the kind that draws it (#409 review m1), so those
    /// parties are one partner grouped by registration.
    /// </summary>
    private static string? Registration(int kind, int index) => kind switch
    {
        0 => null,
        1 => "C-" + (4471900 + index).ToString(CultureInfo.InvariantCulture),
        3 => "C-4471999",
        _ => (20000000 + index).ToString(CultureInfo.InvariantCulture),
    };

    private static readonly bool?[] NaturalPersons = [null, true, false];

    private sealed record Party(string Kind, Guid Id, string Name, string? Registration, bool? NaturalPerson);

    private sealed record Doc(int Party, int Day, decimal Amount);

    private sealed record Case(Party[] Customers, Party[] Vendors, Doc[] Sales, Doc[] Purchases, int ConfirmMask);

    private static Gen<Party[]> PartiesGen(string kind, int start) =>
        Gen.Select(Gen.Int[0, 3], Gen.Int[0, 2], (r, n) => (r, n)).Array[1, 4].Select(ps =>
            ps.Select((p, i) => new Party(
                kind,
                new Guid(string.Create(CultureInfo.InvariantCulture, $"00000000-0000-4000-8000-{start + i:000000000000}")),
                string.Create(CultureInfo.InvariantCulture, $"{kind} {i} OÜ"),
                Registration(NaturalPersons[p.n] == true && p.r >= 2 ? 0 : p.r, start + i), // a natural person has no registry code and shares none
                NaturalPersons[p.n])).ToArray());

    private static Gen<Doc[]> DocsGen(int parties) =>
        Gen.Select(Gen.Int[0, parties - 1], Gen.Int[2, 28], Gen.Int[0, Amounts.Length - 1], (p, d, a) => new Doc(p, d, Amounts[a])).Array[0, 6];

    private static readonly Gen<Case> CaseGen =
        from customers in PartiesGen("customer", 940100)
        from vendors in PartiesGen("vendor", 940200)
        from sales in DocsGen(customers.Length)
        from purchases in DocsGen(vendors.Length)
        from mask in Gen.Int[0, 255]
        select new Case(customers, vendors, sales, purchases, mask);

    private static IModule[] ConfModules() => TaxReturnTestData.Modules(new TestReturnModule(), new ConfirmReturnModule());

    private static Command[] Givens(Case c) =>
    [
        .. c.Customers.Select(p => (Command)new CreateCustomer(Id(), p.Id, p.Name, EstonianPostingGroups.Domestic, 14, p.Registration, null, "Turu 1, Tartu", PartyVatTreatment.Domestic, NaturalPerson: p.NaturalPerson)),
        .. c.Vendors.Select(p => (Command)new CreateVendor(Id(), p.Id, p.Name, EstonianPostingGroups.Domestic, 14, p.Registration, null, "Turu 2, Tartu", VatTreatment: PartyVatTreatment.Domestic, NaturalPerson: p.NaturalPerson)),
        .. c.Sales.Select(d => (Command)Sale(c.Customers[d.Party].Id, Nov(d.Day), Services(1m, d.Amount, EstonianTaxCategories.Standard))),
        .. c.Purchases.Select((d, i) => (Command)Purchase(c.Vendors[d.Party].Id, string.Create(CultureInfo.InvariantCulture, $"X-{i}"), Nov(d.Day), Nov(d.Day), Bought(1m, d.Amount))),
    ];

    /// <summary>
    /// The warnings the model expects, in annex order (sales first) then by the partner's first document. A partner is the
    /// registration number when the party has one, else the party (decision 9); its key is <c>r:</c> with the lowest
    /// party id among the partners of its documents, else <c>p:</c>; its <c>partyId</c> is the party of its latest document,
    /// any of the parties on the latest day when two parties' documents tie on it (the number order then decides), and
    /// <c>partyKind</c> and <c>partyNumber</c> are that party's (command-warnings.md section 7: never its name).
    /// </summary>
    private static List<(string Key, Party[] Parties, decimal Net, string Annex)> ExpectedWarnings(Case c)
    {
        IEnumerable<(string Key, Party[] Parties, decimal Net, string Annex, (int, int) First)> Add(string annex, Party[] parties, Doc[] docs) =>
            docs.Select((d, n) => (d, n, p: parties[d.Party]))
                .GroupBy(x => x.p.Registration ?? "party:" + x.p.Id.ToString("D"), StringComparer.Ordinal)
                .Select(g =>
                {
                    var p = g.First().p;
                    var net = g.Sum(x => x.d.Amount);
                    var listed = p.Registration is { } r && r.Length == 8 && r.All(char.IsAsciiDigit);
                    var lowest = g.Select(x => x.p).OrderBy(x => x.Id.ToString("D"), StringComparer.Ordinal).First();
                    var key = p.Registration is not null ? RegKey(annex, p.Kind, g.Select(x => x.p.Id).ToArray()) : Key(annex, p.Kind, p.Id);
                    Assert.Equal(key, $"{annex}:{(p.Registration is null ? "p" : "r")}:{lowest.Kind}:{lowest.Id:D}");
                    var lastDay = g.Max(x => x.d.Day);
                    var latest = g.Where(x => x.d.Day == lastDay).Select(x => x.p).Distinct().ToArray();
                    var first = g.OrderBy(x => x.d.Day).ThenBy(x => x.n).First();
                    return (Key: key, Parties: latest, Net: net, Annex: annex, First: (first.d.Day, first.n), Warn: net >= 1000.00m && !listed && p.NaturalPerson != true);
                })
                .Where(w => w.Warn)
                .OrderBy(w => w.First)
                .Select(w => (w.Key, w.Parties, w.Net, w.Annex, w.First));

        return [.. Add(ConfirmReturnModule.SalesAnnex, c.Customers, c.Sales).Concat(Add(ConfirmReturnModule.PurchasesAnnex, c.Vendors, c.Purchases))
            .Select(e => (e.Key, e.Parties, e.Net, e.Annex))];
    }

    [Fact]
    public async Task Every_partner_over_the_threshold_is_listed_warned_once_or_a_natural_person_and_filing_needs_every_key() =>
        await CaseGen.SampleAsync(
            async c =>
            {
                // [INVARIANT] No business party is dropped silently.
                var kernel = NewKernel(ConfModules(), Givens(c));
                var reader = new TaxReturnReader(kernel.Catalog, new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer()) { Today = new DateOnly(2027, 1, 21) });
                var preview = (await reader.PeriodAsync(ConfirmReturnModule.Code, November, Ct)).Preview;

                var expected = ExpectedWarnings(c);
                var warnings = Missing(preview.Warnings);
                Assert.Equal(expected.Select(e => e.Key), warnings.Select(w => w.Args!["confirmKey"]));
                for (var i = 0; i < expected.Count; i++)
                {
                    Assert.Equal((expected[i].Annex, Text(expected[i].Net), "1000.00"), (warnings[i].Args!["annex"], warnings[i].Args!["amount"], warnings[i].Args!["threshold"]));
                    var args = warnings[i].Args!;
                    Assert.False(args.ContainsKey("party"));
                    var party = Assert.Single(expected[i].Parties, p => p.Id.ToString("D") == args["partyId"]);
                    Assert.Equal(party.Kind, args["partyKind"]);
                    Assert.Equal(party.Kind == "vendor" ? VendorNo(kernel, party.Id) : CustomerNo(kernel, party.Id), args.GetValueOrDefault("partyNumber"));
                    Assert.All(c.Customers.Concat(c.Vendors), p => Assert.DoesNotContain(p.Name, warnings[i].Message, StringComparison.Ordinal));
                    Assert.Null(ShippedWarnings.Violation(warnings[i], ShippedWarnings.All));
                }

                // Every partner with a matching number over the threshold is listed; nobody warned is listed.
                foreach (var (annex, parties, docs) in new[] { (ConfirmReturnModule.SalesAnnex, c.Customers, c.Sales), (ConfirmReturnModule.PurchasesAnnex, c.Vendors, c.Purchases) })
                {
                    var rows = Annex(preview.Return, annex).Rows;
                    for (var i = 0; i < parties.Length; i++)
                    {
                        var net = docs.Where(d => d.Party == i).Sum(d => d.Amount);
                        var listed = rows.Any(r => r.PartyName == parties[i].Name);
                        var matches = parties[i].Registration is { Length: 8 } r && r.All(char.IsAsciiDigit);
                        Assert.Equal(net >= 1000.00m && matches, listed);
                    }
                }

                // Filing commits exactly when every warned key is confirmed; the keys recorded are the warnings' keys.
                var confirmed = expected.Where((_, i) => (c.ConfirmMask & (1 << i)) != 0).Select(e => e.Key).Reverse().ToArray();
                var command = File(ConfirmReturnModule.Code, November) with { ConfirmedWarnings = confirmed };
                var simulated = Simulate(kernel, command);
                var executed = Try(kernel, command);
                Assert.Equal(Json(simulated.Errors), Json(executed.Errors));
                var missing = expected.Select(e => e.Key).Except(confirmed, StringComparer.Ordinal).ToArray();
                if (missing.Length == 0)
                {
                    Assert.True(executed.Committed, Json(executed.Errors));
                    var filed = Filed(executed);
                    Assert.Equal(expected.Count == 0 ? null : expected.Select(e => e.Key).ToArray(), filed.ConfirmedWarnings?.ToArray());

                    // [INVARIANT] Privacy (decision 9): no confirm key in the filed event carries a registration number.
                    var registrations = c.Customers.Concat(c.Vendors).Select(p => p.Registration).OfType<string>().ToArray();
                    Assert.DoesNotContain(filed.ConfirmedWarnings ?? [], k => registrations.Any(r => k.Contains(r, StringComparison.Ordinal)));
                }
                else
                {
                    Assert.False(executed.Committed);
                    Assert.All(executed.Errors, e => Assert.Equal(TaxReturnErrors.AnnexIdentifierUnconfirmed, e.Code));
                    Assert.Equal(missing, executed.Errors.Select(e => e.Args!["confirmKey"]));
                }
            },
            iter: 60,
            threads: 1,
            print: c => Json(c));
}

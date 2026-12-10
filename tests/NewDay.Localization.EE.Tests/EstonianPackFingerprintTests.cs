using System.Collections;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// ADR 0009 item 5: new pack content is a new pack version, or companies on the old version never receive it (the same
/// version is never applied twice). This pins a fingerprint of the Estonian pack's content per version, so changing
/// a step (an account name, a rate, a series, a new posting group) without raising <see cref="EstonianSetup.Version"/>
/// fails CI. Raising the version: change the content, raise the version, put the new fingerprint below.
/// <para>
/// A command gaining a member does not change the content of a step that leaves the member at its declared default
/// (e.g. <c>account.create</c> gaining <c>cash = false</c>, issue #403, PR #417): such members are left out of the
/// fingerprint, so adding one is not mistaken for new pack content and does not force a version that would re-apply
/// the pack.
/// </para>
/// <para>
/// Because those members are left out, the fingerprint alone cannot see a declared default changing (e.g.
/// <c>DirectPosting = true</c> becoming <c>false</c>: every step that relies on it changes meaning, yet its JSON stays
/// the same). So every member the fingerprint leaves out is also pinned, with its default, in
/// <see cref="LeftOutAtDefault"/>. A changed default fails and needs a new pack version; a new member left at its
/// default only needs a new line there.
/// </para>
/// </summary>
public sealed class EstonianPackFingerprintTests
{
    /// <summary>
    /// The fingerprint of each released pack version's content (SHA-256 of its steps, lowercase hex). Only the current
    /// version's entry is checked; the older entries are history and were computed before members at their default
    /// were left out (PR #417), so they do not match the current scheme.
    /// </summary>
    private static readonly Dictionary<int, string> Released = new()
    {
        [4] = "a94480fd90f2e8bac203a5b054b85d09e91a983089732807c38639c078a7749c",
        [5] = "fc8401e58982efdad7bd3888ab30d18d964fe182ff23355ba9979bc48b2e7924",
        [6] = "58cdd3f55d4754640c7401281b4104eadb3f7d994e666f0df855107bf9c6a1b8", // payments: series PR and PM
        [7] = "515e3b9be79f74d9b1f47b93ab520ce7933272a00925f2b1b513bc38be5220ee", // vat-from-item: OUTSIDE-SCOPE, SERVICES and GOODS default STANDARD, EU and non-EU mappings
        [8] = "9a2366c76afe0b2682b4069909e17d0a984b62f51ad8e06dd330999253a2a844", // month-end: unrealised 3520 and 4520, series GJ and RV
        [9] = "c83df5b782fcc433d510e771dbf5a9148f2eaec8ab7cc9e3d1f0fb7960293a48", // vat-settlement: account 1350 (#314; its branch numbered it 11)
        [10] = "05912f535c515d6dab1ec36d10c42a0e97f18997ecbe58f3814c25d4a2137a48", // slice-4/parties: customer and vendor series C and V (#325, on top of 9)

        // bank-web: series BP (#370). Re-pinned on 3 Dec 2026 (issue #403, PR #417) under the scheme that leaves out
        // members at their declared default; same content as before (main's pack, without account.create's cash member,
        // gives this value). Pinned under the old scheme it was 0cf8a6954beaa7d944698f7b20f3499cc012bf0c142b560fa649ff7984289894.
        [11] = "6ba466718af1fca43057ea821bc0b1337549cad7eda848ef2f6a74fa88371447",
        [12] = "e21c92d08a25129d0ecb5a21a32526819e58cdc12d1fb6d0a7b2beab3d57aad3", // inventory: 1500 no direct posting, account-update:1500, GOODS setup, series ST (#140)
        [13] = "e81f291fbf0ca26f17ca26fac15a447acdc177e9ab99c79888360feb35a0a429", // orders O1: 2110 and 1510 no direct posting, GOODS order setup, series PO and GR (#139)
        [14] = "85130cb9e82dc3915ce1111041e48a4165ceba10b1a6016d5b1e7a240e9f10f4", // orders O2: series SO and SH (#139)
        [15] = "2500c0e53c670c5cbd11aa7077dd1971c22003b4188be283badbc5f80ac455de", // costing part B: series CA (#141)
        [16] = "4c7f8629bed585f67d4918a223473d97ff0d97a4e56145e405516cef63cf7cf1", // orders O3: series PRT and SRT (#139)
        [17] = "c33da8f264cf156d613e65f6b70aeef3f36905f8d301c956f7889ef465c9466a", // manufacturing M1: 1530 4030 4040 4060 PRODUCTS SV; PRODUCTS order setup; 1520 4050 4070 4400, setups, settings, MO MP (#150)
        [18] = "1d063f80b9fe6e79e425592ebe70f4f65d862e48e06df7dcc04294158c47a8b7", // manufacturing M2: 4080, PRODUCTS adjustment and revaluation 4080, capitalisation 4400, GOODS consumption 4000 (#151)
        [19] = "824ac6ae006263fe3ca7156689d03256d8b2e1a3f61e4a267db44442ce674d69", // year-end close B: ledger setup year-end result account 2990 (#71)
        [20] = "9f7f62c806b34d64b692e54743db4e6f6c16375e6955a45e6fb7a09498b17408", // press 5 % from 2022-08-01: PRESS row 2022-08-01, tax-rate-correction:PRESS:2022-01-01 to 9 % (#499; vat-returns-history E5, E6)
        [21] = "8e0c8945fd4a2d295cbf7f021cdb0b801dabdf3d725e952531fa93456a3eacc8", // planning P3: series PLN after v20's last step (#492)
        [22] = "f3aada08f98ec171b0ccb67006688a9c9393d7f7135288b3cb3ac70d4657ee97", // products VAT: PRODUCTS rows of the eu and non-eu mappings, EU and FOREIGN × PRODUCTS → 3000 / 4030 (#599)
    };

    /// <summary>
    /// Every member the fingerprint of the current pack leaves out, as <c>contract/json.path=default</c> (canonical JSON
    /// of the declared default; <c>[]</c> marks a list element), sorted ordinally. Pinned with <c>[11]</c> (PR #417).
    /// Changing a default here is new pack content: raise the pack version. A new member left at its default: add its line.
    /// </summary>
    private static readonly string[] LeftOutAtDefault =
    [
        "account.create/cash=false",
        "account.create/directPosting=true",
        "account.update/blocked=null",
        "account.update/category=null",
        "account.update/expectedVersion=null",
        "account.update/name=null",
        "inventory.set-posting-setup/productionConsumptionAccount=null",
        "ledger-setup.set/unrealizedGainsAccount=null",
        "ledger-setup.set/unrealizedLossesAccount=null",
        "manufacturing.set-settings/capitalisationAccount=null",
        "number-series.define/lastSequence=0",
        "posting.create-product-group/defaultTaxCategory=null",
        "posting.update-product-group/description=null",
        "tax.create-category/deductibleAccount=null",
        "tax.create-category/invoiceNote=null",
        "tax.create-category/payableAccount=null",
        "tax.create-category/reportCode=null",
        "tax.create-category/reverseChargePayableAccount=null",
        "tax.create-category/taxPoint.dayOfFollowingMonth=null",
    ];

    /// <summary>
    /// Every step in order: its key, its command's contract name and its command with a fixed id, as canonical JSON
    /// without the members left at their declared default.
    /// </summary>
    internal static string Fingerprint(SetupPack pack) => Fingerprint(pack.Steps.Select(s => (s.Key, s.Create(Guid.Empty))));

    private static string Fingerprint(IEnumerable<(string Key, Command Command)> steps)
    {
        var content = steps
            .Select(s => new { s.Key, Command = ContractNameAttribute.Of(s.Command.GetType()), Content = Content(s.Command).Json })
            .ToArray();
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(KernelJson.Canonical(content))));
    }

    /// <summary>The members the fingerprint of <paramref name="pack"/> leaves out, as in <see cref="LeftOutAtDefault"/>.</summary>
    private static SortedSet<string> LeftOut(SetupPack pack) =>
        new(pack.Steps.SelectMany(s => Content(s.Create(Guid.Empty)).LeftOut), StringComparer.Ordinal);

    /// <summary>
    /// The command as canonical JSON without the members (at any depth) whose value is the declared default, and those
    /// members as <c>contract/json.path=default</c>.
    /// </summary>
    private static (string Json, IReadOnlyList<string> LeftOut) Content(Command command)
    {
        var node = JsonNode.Parse(KernelJson.Canonical(command))!;
        var leftOut = new List<string>();
        DropDefaults(node, command, $"{ContractNameAttribute.Of(command.GetType())}/", leftOut);
        return (node.ToJsonString(KernelJson.CanonicalOptions), leftOut);
    }

    /// <summary>
    /// Removes from <paramref name="node"/> every member bound to a constructor parameter with a default whose value
    /// equals that default, and records it. An <see cref="Optional{T}"/> member given as null is an Optional, not its
    /// default (null), so a step that clears a value keeps it; a left-out one is not written at all.
    /// </summary>
    private static void DropDefaults(JsonNode? node, object? value, string path, List<string> leftOut)
    {
        if (node is null || value is null)
        {
            return;
        }

        if (node is JsonArray array && value is IEnumerable items and not string)
        {
            var index = 0;
            foreach (var item in items)
            {
                if (index < array.Count)
                {
                    DropDefaults(array[index], item, path + "[]", leftOut);
                }

                index++;
            }

            return;
        }

        if (node is not JsonObject obj)
        {
            return;
        }

        var typeInfo = KernelJson.CanonicalOptions.GetTypeInfo(value.GetType());
        if (typeInfo.Kind != JsonTypeInfoKind.Object)
        {
            return;
        }

        foreach (var property in typeInfo.Properties)
        {
            if (property.Get is null || !obj.ContainsKey(property.Name))
            {
                continue;
            }

            var member = property.Get(value);
            var memberPath = path.EndsWith('/') ? path + property.Name : $"{path}.{property.Name}";
            if (property.AssociatedParameter is { HasDefaultValue: true } parameter && Equals(member, parameter.DefaultValue))
            {
                obj.Remove(property.Name);
                leftOut.Add($"{memberPath}={JsonSerializer.Serialize(parameter.DefaultValue, property.PropertyType, KernelJson.CanonicalOptions)}");
            }
            else
            {
                DropDefaults(obj[property.Name], member, memberPath, leftOut);
            }
        }
    }

    [Fact]
    public void The_pack_content_of_the_current_version_is_the_released_one()
    {
        Assert.True(
            Released.TryGetValue(EstonianSetup.Version, out var expected),
            $"Pack version {EstonianSetup.Version} has no pinned fingerprint; add [{EstonianSetup.Version}] = \"{Fingerprint(EstonianSetup.Pack)}\".");
        Assert.True(
            expected == Fingerprint(EstonianSetup.Pack),
            $"The content of Estonian pack version {EstonianSetup.Version} changed. New content needs a new pack version (ADR 0009 item 5): raise EstonianSetup.Version and pin its fingerprint {Fingerprint(EstonianSetup.Pack)}.");
    }

    [Fact]
    public void Version_19_is_the_released_version_18_plus_only_the_year_end_result_account_step()
    {
        // Year-end close YE4 / erratum YEE20 (#71): v19 adds one step and changes no step of v18. Without the v19 step,
        // version 19 as the pack history rebuilds it (vat-returns-history decision E8) hashes to v18's released pin.
        var v19Pack = EstonianPackHistory.At(19);
        var v19 = Assert.Single(v19Pack.Steps, s => s.Key == "ledger-setup:year-end-result-account");
        Assert.Equal(PackStepKind.Modifying, v19.Kind);
        var v18 = v19Pack.Steps.Where(s => s.Key != v19.Key).Select(s => (s.Key, s.Create(Guid.Empty)));

        Assert.Equal(Released[18], Fingerprint(v18));
    }

    [Fact]
    public void The_pack_history_rebuilds_the_released_version_19_from_the_current_pack()
    {
        // [SCENARIO] PP11 (vat-returns-history "EE pack v20", decision E8): the current pack minus v20's two steps, with
        // PRESS's 5 % row back on 2022-01-01, hashes to the released v19 pin.
        Assert.Equal(Released[19], Fingerprint(EstonianPackHistory.At(19)));
    }

    [Fact]
    public void Version_20_is_the_released_version_19_with_the_press_row_from_2022_08_01_and_the_correction_step_last()
    {
        // [SCENARIO] PP1, PP11 (#499): v20 changes PRESS's 5 % row from 2022-01-01 to 2022-08-01 (in the category's table
        // and its rate-row step, in place) and appends tax-rate-correction:PRESS:2022-01-01; nothing else. Version 20 is
        // the pack history's rebuild since v21.
        var v20 = EstonianPackHistory.At(20);
        Assert.Equal(Fingerprint(Version20From(EstonianPackHistory.At(19))), Fingerprint(v20));
        Assert.Equal(Released[20], Fingerprint(v20));
        Assert.Equal(EstonianPackHistory.At(19).Steps.Count + 1, v20.Steps.Count);
    }

    [Fact]
    public void Version_21_is_the_released_version_20_plus_only_the_planning_series_PLN_last()
    {
        // Planning P3 (#492): v21 appends one step, the proposal set series PLN, after v20's last step; nothing else.
        // Version 21 is the pack history's rebuild since v22 (#599).
        var v21 = EstonianPackHistory.At(21);
        var v20 = EstonianPackHistory.At(20);
        Assert.Equal(v20.Steps.Select(s => s.Key).Append(EstonianPackHistory.PlanningSeries21), v21.Steps.Select(s => s.Key));
        var series = Assert.IsType<DefineNumberSeries>(v21.Steps[^1].Create(Guid.Empty));
        Assert.Equal(("PLN", "PLN-"), (series.Code, series.Prefix));
        Assert.Equal(Released[21], Fingerprint(v21));
    }

    [Fact]
    public void Version_22_is_the_released_version_21_plus_only_the_four_products_VAT_steps()
    {
        // Spec ee-products-vat-mapping (#599): v22 adds the two PRODUCTS mapping steps and the general setups EU × PRODUCTS
        // and FOREIGN × PRODUCTS; every step of v21 keeps its content and its order. Without the four, v22 hashes to v21's pin.
        Assert.Equal(22, EstonianSetup.Version);
        var current = EstonianSetup.Pack.Steps;
        Assert.Equal(EstonianPackHistory.At(21).Steps.Count + 4, current.Count);
        Assert.Equal(
            EstonianPackHistory.Version22Keys.Order(StringComparer.Ordinal),
            current.Select(s => s.Key).Where(k => EstonianPackHistory.IntroducedIn(k) == 22).Order(StringComparer.Ordinal));
        var withoutV22 = current.Where(s => !EstonianPackHistory.Version22Keys.Contains(s.Key)).Select(s => (s.Key, s.Create(Guid.Empty)));
        Assert.Equal(Released[21], Fingerprint(withoutV22));
    }

    [Fact]
    public void The_released_version_20_pin_is_version_19_with_exactly_the_v20_changes()
    {
        // Independent of the current pack's version: the [20] pin is v19's released content plus the spec's changes.
        Assert.Equal(Released[19], Fingerprint(EstonianPackHistory.At(19)));
        Assert.Equal(Released[20], Fingerprint(Version20From(EstonianPackHistory.At(19))));
    }

    /// <summary>
    /// Version 20 as decisions E5 and E6 of docs/specs/vat-returns-history.md ("EE pack v20") describe it, built from
    /// <paramref name="v19"/>: PRESS's 5 % row from 2022-08-01 instead of 2022-01-01 in the category's table and in its
    /// rate-row step (same place), and <c>tax.set-rate</c> PRESS 2022-01-01 9 as the last step.
    /// </summary>
    private static (string Key, Command Command)[] Version20From(SetupPack v19)
    {
        var from19 = new DateOnly(2022, 1, 1);
        var from20 = new DateOnly(2022, 8, 1);
        var steps = v19.Steps.Select(s => (s.Key, Command: s.Create(Guid.Empty))).Select(s => s.Key switch
        {
            "tax-category:PRESS" => (s.Key, (Command)((CreateTaxCategory)s.Command with
            {
                Rates = [.. ((CreateTaxCategory)s.Command).Rates.Select(r => r.ValidFrom == from19 ? new TaxRate(from20, r.Percent) : r)],
            })),
            "tax-rate:PRESS:2022-01-01" => ("tax-rate:PRESS:2022-08-01", new SetTaxRate(Guid.Empty, "PRESS", from20, 5m)),
            _ => s,
        }).ToList();
        steps.Add(("tax-rate-correction:PRESS:2022-01-01", new SetTaxRate(Guid.Empty, "PRESS", from19, 9m)));
        return [.. steps];
    }

    [Fact]
    public void The_members_left_out_at_their_default_are_the_pinned_ones()
    {
        var actual = LeftOut(EstonianSetup.Pack);
        var pinned = new SortedSet<string>(LeftOutAtDefault, StringComparer.Ordinal);
        static string Member(string entry) => entry.Split('=', 2)[0];

        // A pinned member now left out with another default, or no longer left out: the steps that relied on the old
        // default mean something else, which the fingerprint cannot see.
        var changed = pinned.Where(p => !actual.Contains(p)).ToArray();
        Assert.True(
            changed.Length == 0,
            $"The default of a member the Estonian pack leaves out changed (or it is no longer left out): {string.Join(", ", changed)}; "
            + $"now {string.Join(", ", actual.Where(a => changed.Any(c => Member(c) == Member(a))).DefaultIfEmpty("not left out"))}. "
            + $"That changes the content of pack version {EstonianSetup.Version}: raise EstonianSetup.Version (ADR 0009 item 5), pin its fingerprint and update LeftOutAtDefault.");

        // A member newly left out at its default (a command gained it): same content, so only its line is needed.
        var added = actual.Where(a => !pinned.Contains(a)).ToArray();
        Assert.True(
            added.Length == 0,
            $"The Estonian pack fingerprint now leaves out {string.Join(", ", added.Select(a => $"\"{a}\""))}. If a command gained "
            + "that member, add the line(s) to LeftOutAtDefault (no new pack version). If an existing default changed, raise the pack version.");
    }

    [Fact]
    public void The_pinned_members_are_sorted_and_unique()
    {
        Assert.Equal(LeftOutAtDefault.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal), LeftOutAtDefault);
    }

    [Fact]
    public void A_changed_default_is_seen_through_the_left_out_members()
    {
        // The fingerprint cannot tell these apart (both leave the member out); the left-out list can.
        var released = new[] { ("probe:1", (Command)new ProbeAfter(Guid.Empty, "1000", 2.50m)) };
        var changed = new[] { ("probe:1", (Command)new ProbeDefaultChanged(Guid.Empty, "1000", 2.50m)) };

        Assert.Equal(Fingerprint(released), Fingerprint(changed));
        Assert.Contains("fingerprint-probe.create/cash=false", Content(released[0].Item2).LeftOut);
        Assert.Contains("fingerprint-probe.create/cash=true", Content(changed[0].Item2).LeftOut);
        Assert.DoesNotContain("fingerprint-probe.create/cash=false", Content(changed[0].Item2).LeftOut);
    }

    [Fact]
    public void The_fingerprint_sees_a_changed_step()
    {
        // Guards the fingerprint: dropping one step must change it.
        var pack = EstonianSetup.Pack;
        var fewer = new SetupPack(pack.Code, pack.Version, pack.Country, [.. pack.Steps.Skip(1)]);

        Assert.NotEqual(Fingerprint(pack), Fingerprint(fewer));
    }

    [Fact]
    public void The_fingerprint_ignores_a_member_left_at_its_default()
    {
        // The same step before and after its command gained members; the step leaves the new ones at their defaults.
        var before = Fingerprint([("probe:1", new ProbeBefore(Guid.Empty, "1000", 2.50m))]);
        var after = Fingerprint([("probe:1", new ProbeAfter(Guid.Empty, "1000", 2.50m))]);

        // The new members really are written by the serializer; only the fingerprint leaves them out.
        var json = KernelJson.Canonical(new ProbeAfter(Guid.Empty, "1000", 2.50m));
        Assert.Contains("\"cash\":false", json, StringComparison.Ordinal);
        Assert.Contains("\"note\":null", json, StringComparison.Ordinal);
        Assert.Contains("\"precision\":2", json, StringComparison.Ordinal);
        Assert.Equal(before, after);
    }

    [Theory]
    [InlineData(true, null, 2)]
    [InlineData(false, "", 2)]
    [InlineData(false, "kassa", 2)]
    [InlineData(false, null, 0)]
    public void The_fingerprint_sees_a_new_member_given_a_value_other_than_its_default(bool cash, string? note, int precision)
    {
        // False and zero are content when the declared default is something else (precision defaults to 2).
        var before = Fingerprint([("probe:1", new ProbeBefore(Guid.Empty, "1000", 2.50m))]);
        var after = Fingerprint([("probe:1", new ProbeAfter(Guid.Empty, "1000", 2.50m, cash, note, precision))]);

        Assert.NotEqual(before, after);
    }

    [Fact]
    public void The_fingerprint_sees_an_existing_member_moved_to_its_default()
    {
        var given = Fingerprint([("probe:1", new ProbeAfter(Guid.Empty, "1000", 2.50m, Cash: true))]);
        var atDefault = Fingerprint([("probe:1", new ProbeAfter(Guid.Empty, "1000", 2.50m, Cash: false))]);

        Assert.NotEqual(given, atDefault);
    }

    [Fact]
    public void Members_at_their_default_are_left_out_inside_nested_records_and_lists()
    {
        var command = new ProbeNested(
            Guid.Empty,
            new ProbeLine("H", Scale: 3),
            [new ProbeLine("A", Scale: 3), new ProbeLine("B", Flag: true)]);

        var (json, leftOut) = Content(command);
        var root = JsonNode.Parse(json)!.AsObject();
        var head = root["head"]!.AsObject();
        var lines = root["lines"]!.AsArray();

        // Left at its default and dropped: head.flag, lines[0].flag, lines[1].scale. Not at default and kept: the rest.
        Assert.False(head.ContainsKey("flag"));
        Assert.Equal(3, (int)head["scale"]!);
        Assert.False(lines[0]!.AsObject().ContainsKey("flag"));
        Assert.Equal(3, (int)lines[0]!["scale"]!);
        Assert.True((bool)lines[1]!["flag"]!);
        Assert.False(lines[1]!.AsObject().ContainsKey("scale"));
        Assert.Equal(
            ["fingerprint-probe.nested/head.flag=false", "fingerprint-probe.nested/lines[].flag=false", "fingerprint-probe.nested/lines[].scale=2"],
            leftOut.Order(StringComparer.Ordinal));

        // And a nested change still changes the fingerprint.
        var changed = command with { Lines = [new ProbeLine("A", Scale: 3), new ProbeLine("B", Flag: true, Scale: 4)] };
        Assert.NotEqual(Fingerprint([("probe:1", command)]), Fingerprint([("probe:1", changed)]));
    }

    [Fact]
    public void The_fingerprint_sees_a_cash_account_step()
    {
        // #403: an account step marked cash is new content, while the pack's steps (all cash = false) are not.
        var pack = EstonianSetup.Pack;
        var account = pack.Steps.First(s => s.Create(Guid.Empty) is CreateAccount);
        var cash = account with { Create = id => ((CreateAccount)account.Create(id)) with { Cash = true } };
        var marked = new SetupPack(pack.Code, pack.Version, pack.Country, [.. pack.Steps.Select(s => s == account ? cash : s)]);

        Assert.False(((CreateAccount)account.Create(Guid.Empty)).Cash);
        Assert.NotEqual(Fingerprint(pack), Fingerprint(marked));
    }

    [Fact]
    public void The_fingerprint_tells_an_optional_member_given_as_null_from_one_left_out()
    {
        // account.update: a left-out Optional keeps the stored value, one given as null clears it; different content.
        var leftOut = Fingerprint([("update:1000", new UpdateAccount(Guid.Empty, "1000"))]);
        var cleared = Fingerprint([("update:1000", new UpdateAccount(Guid.Empty, "1000", Cash: Optional.Clear<bool?>()))]);
        var given = Fingerprint([("update:1000", new UpdateAccount(Guid.Empty, "1000", Cash: Optional.Of((bool?)false)))]);

        Assert.Equal(3, new[] { leftOut, cleared, given }.Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>A pack command as released.</summary>
    [ContractName("fingerprint-probe.create")]
    private sealed record ProbeBefore(Guid CommandId, string No, decimal Rate) : Command(CommandId);

    /// <summary>The same command after it gained members with defaults (same contract name).</summary>
    [ContractName("fingerprint-probe.create")]
    private sealed record ProbeAfter(Guid CommandId, string No, decimal Rate, bool Cash = false, string? Note = null, int Precision = 2)
        : Command(CommandId);

    /// <summary>The same command after the declared default of <c>Cash</c> changed (same contract name).</summary>
    [ContractName("fingerprint-probe.create")]
    private sealed record ProbeDefaultChanged(Guid CommandId, string No, decimal Rate, bool Cash = true, string? Note = null, int Precision = 2)
        : Command(CommandId);

    /// <summary>A command with a nested record and a list of them.</summary>
    [ContractName("fingerprint-probe.nested")]
    private sealed record ProbeNested(Guid CommandId, ProbeLine Head, IReadOnlyList<ProbeLine> Lines) : Command(CommandId);

    /// <summary>A nested record with defaults.</summary>
    private sealed record ProbeLine(string Code, bool Flag = false, int Scale = 2);
}

using System.Text.Json.Nodes;
using NewDay.Contracts.Tests.Toy;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec docs/specs/approval-review-card.md, RVA37 (#116), written with the implementation: an internal command that a person can
/// approve, and the operation that is the right to it, have a name in the UI metadata, though <c>commands</c> lists neither. A card, a
/// missing permission and <c>approval.asker-not-permitted</c> name them. No Docker.
/// </summary>
public sealed class ApproverLabelTests
{
    private static readonly Lazy<ContractSet> Shipped = new(() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())));

    private static JsonObject Labels(ContractSet contracts) => Obj(Obj(contracts.ToUiMetadata()["messages"])["commands"]);

    private static (string?, string?) Said(JsonObject labels, string name) => ((string?)labels[name]!["en"], (string?)labels[name]!["et"]);

    [Fact]
    public void RVA37_every_shipped_command_that_a_person_can_only_approve_and_its_operation_have_a_name_in_both_languages()
    {
        var approvable = Shipped.Value.Commands.Where(c => c.ApproverOperation is not null).ToArray();

        var labels = Labels(Shipped.Value);

        Assert.NotEmpty(approvable);
        Assert.All(approvable.SelectMany(c => new[] { c.Name, c.ApproverOperation! }), name =>
        {
            Assert.True(labels.ContainsKey(name), $"{name} has no label in messages.commands.");
            var (en, et) = Said(labels, name);
            Assert.False(string.IsNullOrWhiteSpace(en) || string.IsNullOrWhiteSpace(et), $"{name} needs a label in en and et.");
            Assert.NotEqual(en, et);
            Assert.NotEqual(name, en);
        });

        // Every other command is in `commands`, or a person never reads of it.
        Assert.Empty(labels.Select(l => l.Key).Intersect(Shipped.Value.Commands.Except(approvable).Select(c => c.Name), StringComparer.Ordinal));
    }

    [Fact]
    public void RVA37_the_name_of_the_logo_and_of_its_upload_are_theirs()
    {
        var labels = Labels(Shipped.Value);

        Assert.Equal(("Set company logo", "Määra ettevõtte logo"), Said(labels, "documents.set-company-logo"));
        Assert.Equal(("Upload company logo", "Laadi üles ettevõtte logo"), Said(labels, "documents.upload-logo"));
    }

    [Fact]
    public void RVA37_a_command_whose_operation_no_route_names_keeps_its_own_label_and_no_module_without_one_adds_any()
    {
        var stamp = Labels(ContractSet.Generate(ModuleCatalog.Build([new StampModule()])));

        Assert.Equal(["stamp.set"], stamp.Select(l => l.Key));
        Assert.Equal(("Set stamp", "Määra tempel"), Said(stamp, "stamp.set"));
        Assert.Empty(Labels(ContractSet.Generate(ModuleCatalog.Build([new ToyModule()]))));
    }
}

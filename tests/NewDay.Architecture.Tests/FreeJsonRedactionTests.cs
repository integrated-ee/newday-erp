using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Contracts;
using NewDay.Kernel;

namespace NewDay.Architecture.Tests;

/// <summary>
/// Spec docs/specs/agent-redaction.md decision 6, AR49 (#116). The redactor walks the members of a type, and a member that holds free
/// JSON has none to walk. So it says which command's fields it holds, or stands here because it holds no command's.
/// </summary>
public sealed class FreeJsonRedactionTests
{
    private static readonly string[] NoCommand =
    [
        // Scalars whose strings are codes: the catalogue refuses anything else (policy-order-totals decision 1).
        "PolicyFactsEntry.Values",

        // What a company or a module declares about a field or an action, the same for every record.
        "AddCustomField.Default", "UpdateCustomField.Default", "CustomFieldDefinition.Default",
        "PartnerRecordMigrationStep.DefaultValue", "ViewListActionExtension.Prefill",

        // The values of custom fields: the member that holds them says who sees them.
        "CustomValues.Values",

        // A partner module's own JSON: its manifest describes it, and no .NET type does.
        "PartnerCommand.Payload", "PartnerEvent.Payload", "PartnerRecordState.Data",
    ];

    [Fact]
    public void AR49_a_member_that_holds_free_json_says_which_commands_fields_they_are()
    {
        // [SCENARIO] AR49: over every public type of the shipped modules and the kernel.
        var members = Members(Assemblies().SelectMany(a => a.GetExportedTypes())).Where(p => IsFreeJson(p.PropertyType)).ToArray();

        var marked = members.Where(p => Markers(p).Any()).Select(Name).Order(StringComparer.Ordinal);
        var unmarked = members.Where(p => !Markers(p).Any()).Select(Name).Order(StringComparer.Ordinal);

        Assert.Equal(["ProposedStep.Input", "ScheduledStep.Arguments"], marked);
        Assert.Equal(NoCommand.Order(StringComparer.Ordinal), unmarked);
        Assert.All(members.SelectMany(p => Markers(p).Select(m => (p, m))), x =>
            Assert.Equal(typeof(string), x.p.DeclaringType!.GetProperty(x.m)?.PropertyType));
    }

    /// <summary>What a text member that holds JSON is called: the last word of its name.</summary>
    private static readonly string[] JsonNames = ["Json", "Arguments", "Input", "Payload"];

    /// <summary>JSON as text that no reader gets as a stored command's fields.</summary>
    private static readonly string[] TextOfNoCommand =
    [
        // What the server itself declares, and an audit row as the kernel reads it from its table: neither leaves the server like that.
        "DeclaredEndpoints.Json", "StoredAudit.CommandJson",

        // The manifest of an extension package, as it was signed.
        "ExtensionPackageBundle.ManifestJson", "InstallExtension.ManifestJson", "InstalledExtensionState.ManifestJson", "VerifiedExtensionPackage.ManifestJson",
    ];

    [Fact]
    public void AR49_json_held_as_text_says_which_commands_fields_it_holds()
    {
        // [SCENARIO] AR49 (#960): a text does not tell by its type that it is JSON, so it is found by its name, over every type
        // of those assemblies and of the contracts, internal ones too: a view need not be public. A view that copies a stored command
        // as text carries the marker of the member it copies.
        var members = Members(Assemblies().Append(typeof(ReadRedaction).Assembly).SelectMany(a => a.GetTypes()).Where(t => !t.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false))).Where(p => p.PropertyType == typeof(string) && JsonNames.Any(n => p.Name.EndsWith(n, StringComparison.Ordinal))).ToArray();

        var marked = members.Where(p => Markers(p).Any()).Select(Name).Order(StringComparer.Ordinal);
        var unmarked = members.Where(p => !Markers(p).Any()).Select(Name).Order(StringComparer.Ordinal);

        Assert.Equal(["ScheduleStepView.Arguments"], marked);
        Assert.Equal(TextOfNoCommand.Order(StringComparer.Ordinal), unmarked);
        Assert.All(members.SelectMany(p => Markers(p).Select(m => (p, m))), x =>
            Assert.Equal(typeof(string), x.p.DeclaringType!.GetProperty(x.m)?.PropertyType));
    }

    /// <summary>The assemblies of the shipped modules and the kernel.</summary>
    private static IEnumerable<Assembly> Assemblies()
    {
        var catalog = ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules());
        return catalog.Commands.Keys.Concat(catalog.Events.Keys).Concat(catalog.Records.Values).Append(typeof(ModuleCatalog)).Append(typeof(Command))
            .Select(t => t.Assembly).Distinct();
    }

    /// <summary>The public members the types declare, without indexers.</summary>
    private static IEnumerable<PropertyInfo> Members(IEnumerable<Type> types) => types
        .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
        .Where(p => p.GetIndexParameters().Length == 0);

    private static string Name(PropertyInfo property) => property.DeclaringType!.Name + "." + property.Name;

    /// <summary>The sibling that names the command, from the marker on the property or on the constructor parameter it comes from.</summary>
    private static IEnumerable<string> Markers(PropertyInfo property) => ReadMembers.Of(property.DeclaringType!)
        .Where(m => m.Property.Name == property.Name)
        .SelectMany(m => m.Attributes)
        .Select(a => a switch
        {
            StoredArgumentsAttribute arguments => arguments.CommandMember,
            PersonalDataCommandAttribute command => command.CommandMember,
            _ => null,
        })
        .OfType<string>();

    private static bool IsFreeJson(Type type) =>
        type == typeof(JsonElement) || type == typeof(JsonDocument) || typeof(JsonNode).IsAssignableFrom(type)
        || (type.HasElementType && IsFreeJson(type.GetElementType()!))
        || (type.IsGenericType && type.GetGenericArguments().Any(IsFreeJson));
}

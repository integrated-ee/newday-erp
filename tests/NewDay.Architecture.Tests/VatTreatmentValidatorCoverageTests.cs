using System.Reflection;
using NewDay.Kernel;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Architecture.Tests;

/// <summary>
/// Spec <c>docs/specs/vat-treatment-person-only.md</c> decisions 5 and 6, written by the implementer: a party's VAT
/// treatment reaches its record by update, or by a proposal followed by an acceptance. So every shipped module (a country
/// or EU pack above all) that validates <c>customer.update</c> or <c>vendor.update</c> must also validate the proposal and
/// the acceptance; otherwise a rule such as the Estonian pack's foreign-VAT-number check could be bypassed by proposing
/// and accepting instead of updating. A module that validates the update for something else registers the two as well
/// (they may return no errors) and says so.
/// </summary>
public sealed class VatTreatmentValidatorCoverageTests
{
    public static readonly TheoryData<string, string, string> Parties = new()
    {
        { nameof(UpdateCustomer), nameof(ProposeCustomerVatTreatment), nameof(AcceptCustomerVatTreatment) },
        { nameof(UpdateVendor), nameof(ProposeVendorVatTreatment), nameof(AcceptVendorVatTreatment) },
    };

    private static readonly Dictionary<string, Type> Commands = new[]
    {
        typeof(UpdateCustomer), typeof(ProposeCustomerVatTreatment), typeof(AcceptCustomerVatTreatment),
        typeof(UpdateVendor), typeof(ProposeVendorVatTreatment), typeof(AcceptVendorVatTreatment),
    }.ToDictionary(t => t.Name, StringComparer.Ordinal);

    [Theory]
    [MemberData(nameof(Parties))]
    public void Every_module_that_validates_a_party_update_also_validates_its_treatment_proposal_and_acceptance(string update, string propose, string accept)
    {
        var validating = 0;
        foreach (var module in global::NewDay.Server.Distribution.Modules())
        {
            var validated = ValidatedCommands(module);
            if (!validated.Contains(Commands[update]))
            {
                continue;
            }

            validating++;
            Assert.True(
                validated.Contains(Commands[propose]) && validated.Contains(Commands[accept]),
                $"Module {module.Name} validates {update} but not {propose} and {accept}: a person accepting an agent's proposal would bypass its rule.");
        }

        // Guards the check above: the Estonian pack validates both party updates, so the theory cannot pass on nothing.
        Assert.True(validating > 0, $"No shipped module validates {update}; the recording builder may have missed it.");
    }

    /// <summary>The command types <paramref name="module"/> registers a validator for, recorded by a builder that keeps nothing else.</summary>
    private static HashSet<Type> ValidatedCommands(IModule module)
    {
        var builder = DispatchProxy.Create<IModuleBuilder, RecordingBuilder>();
        var recorder = (RecordingBuilder)(object)builder;
        recorder.Self = builder;
        recorder.Name = module.Name;
        module.Register(builder);
        return recorder.Validated;
    }

    /// <summary>An <see cref="IModuleBuilder"/> that records the command type of every <c>Validate</c> call and ignores the rest.</summary>
    public class RecordingBuilder : DispatchProxy
    {
        public IModuleBuilder? Self { get; set; }

        public string Name { get; set; } = "";

        public HashSet<Type> Validated { get; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            if (targetMethod.Name == "get_" + nameof(IModuleBuilder.ModuleName))
            {
                return Name;
            }

            if (targetMethod.Name == nameof(IModuleBuilder.Validate) && targetMethod.IsGenericMethod)
            {
                Validated.Add(targetMethod.GetGenericArguments()[0]);
            }

            return targetMethod.ReturnType == typeof(IModuleBuilder) ? Self
                : targetMethod.ReturnType.IsValueType && targetMethod.ReturnType != typeof(void) ? Activator.CreateInstance(targetMethod.ReturnType)
                : null;
        }
    }
}

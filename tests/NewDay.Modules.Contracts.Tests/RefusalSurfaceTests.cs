using System.Reflection;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Contracts.Tests.ContractTestData;

namespace NewDay.Modules.Contracts.Tests;

/// <summary>
/// Spec contracts §9.2 and §9.6 "Labels and texts" (#304): the new events, the server-filled member, the new error and
/// warning codes with their en and et texts, the record's billing problem, the declared filled members.
/// </summary>
public sealed class RefusalSurfaceTests
{
    private static ModuleCatalog Catalog => ModuleCatalog.Build(ScheduledModules());

    private static FieldInfo Code(string name) => typeof(ContractErrors).GetField(name, BindingFlags.Public | BindingFlags.Static)!;

    private static string? Text<T>(MemberInfo member, string language) where T : Attribute =>
        member.GetCustomAttributes(typeof(T), inherit: false).Cast<Attribute>()
            .Select(a => a switch { TextAttribute t when t.Language == language => t.Text, NextStepAttribute n when n.Language == language => n.Text, _ => null })
            .SingleOrDefault(t => t is not null);

    [Fact]
    public void The_module_records_the_refusal_events_by_their_contract_names()
    {
        var events = Catalog.Events;

        Assert.Equal("contract.billing-refused", events[typeof(ContractBillingRefused)]);
        Assert.Equal("contract.billing-refusal-cleared", events[typeof(ContractBillingRefusalCleared)]);
    }

    [Theory]
    [InlineData(typeof(ContractBillingRefused), "Contract billing refused", "Lepingu arveldamisest keelduti")]
    [InlineData(typeof(ContractBillingRefusalCleared), "Contract billing problem cleared", "Lepingu arveldamise probleem kõrvaldatud")]
    public void The_refusal_events_have_their_titles_in_english_and_estonian(Type type, string en, string et)
    {
        var labels = type.GetCustomAttributes<LabelAttribute>(inherit: false).ToDictionary(l => l.Language, l => l.Text, StringComparer.Ordinal);

        Assert.Equal(en, labels["en"]);
        Assert.Equal(et, labels["et"]);
    }

    [Fact]
    public void Refused_is_server_filled_with_its_labels_and_the_input_declares_it_filled_next_to_the_billing_date()
    {
        var parameter = typeof(RunContractBilling).GetConstructors().Single().GetParameters().Single(p => p.Name == nameof(RunContractBilling.Refused));

        Assert.True(parameter.IsDefined(typeof(ServerFilledAttribute), inherit: false));
        Assert.True(parameter.HasDefaultValue && parameter.DefaultValue is null);
        var labels = parameter.GetCustomAttributes<LabelAttribute>().ToDictionary(l => l.Language, l => l.Text, StringComparer.Ordinal);
        Assert.Equal(("Refused contracts", "Keeldutud lepingud"), (labels["en"], labels["et"]));

        // ScheduledInput<RunContractBilling>(BillingDate, Refused): a schedule step with arguments {} still saves.
        Assert.Contains(typeof(RunContractBilling), Catalog.ScheduledInputCommands);
    }

    [Fact]
    public void The_stored_errors_are_marked_not_personal_data()
    {
        var parameter = typeof(ContractBillingRefused).GetConstructors().Single().GetParameters().Single(p => p.Name == nameof(ContractBillingRefused.Errors));

        Assert.Equal("codes, fields, rules and typed args only", parameter.GetCustomAttribute<NotPersonalDataAttribute>()?.Reason);
        Assert.DoesNotContain(typeof(BillingError).GetProperties(), p => p.Name is "Message" or "Reason");
    }

    [Fact]
    public void The_refused_list_error_has_its_texts_in_english_and_estonian()
    {
        var field = Code(nameof(ContractErrors.RefusedListSchedulerOnly));

        Assert.Equal("contract.refused-list-scheduler-only", ContractErrors.RefusedListSchedulerOnly);
        Assert.Equal("Only the scheduler can list contracts to leave out of a billing run.", Text<TextAttribute>(field, "en"));
        Assert.Equal("Arveldusest välja jäetavaid lepinguid saab loetleda ainult ajastaja.", Text<TextAttribute>(field, "et"));
    }

    [Fact]
    public void The_period_not_billed_warning_has_its_texts_and_next_steps_in_english_and_estonian()
    {
        var field = Code(nameof(ContractErrors.PeriodNotBilled));

        Assert.Equal("contract.period-not-billed", ContractErrors.PeriodNotBilled);
        Assert.Equal("Contract {contract} was not billed for the period from {periodStart:date}.", Text<TextAttribute>(field, "en"));
        Assert.Equal("Lepingut {contract} ei arveldatud perioodi eest alates {periodStart:date}.", Text<TextAttribute>(field, "et"));
        Assert.Equal("Fix what the error names; the next billing run bills the period.", Text<NextStepAttribute>(field, "en"));
        Assert.Equal("Paranda vea põhjus; järgmine arveldus arveldab perioodi.", Text<NextStepAttribute>(field, "et"));
    }

    [Fact]
    public void The_warning_is_in_the_shipped_warning_table_with_its_three_args()
    {
        // Spec command-warnings: every shipped warning keeps its row; this one names a contract code, a date and an error code.
        var rule = Assert.Single(ShippedWarnings.All, w => w.Code == ContractErrors.PeriodNotBilled);

        Assert.Equal(["contract", "error", "periodStart"], rule.Args.Select(a => a.Name).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void The_record_shows_the_billing_problem_with_its_labels()
    {
        var parameter = typeof(ContractView).GetConstructors().Single().GetParameters()[^1];

        Assert.Equal(nameof(ContractView.BillingProblem), parameter.Name);
        var labels = parameter.GetCustomAttributes<LabelAttribute>().ToDictionary(l => l.Language, l => l.Text, StringComparer.Ordinal);
        Assert.Equal(("Billing problem", "Arveldamise probleem"), (labels["en"], labels["et"]));
    }

    [Fact]
    public void The_run_event_leaves_refused_out_of_its_json_while_null_and_keeps_it_when_set()
    {
        Assert.DoesNotContain("refused", Json(new ContractBillingRunCompleted(Nov(1), null, 1, 0)), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"refused\":2", Json(new ContractBillingRunCompleted(Nov(1), null, 1, 0, 2)), StringComparison.Ordinal);
    }
}

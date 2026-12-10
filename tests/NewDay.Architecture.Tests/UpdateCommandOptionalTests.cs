using System.Reflection;
using NewDay.Kernel;
using NewDay.Modules.Crm;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Projects;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Architecture.Tests;

/// <summary>
/// slice-1-hardening decision 1 and review M2: on a master-data <c>*.update</c> command a member left out keeps
/// its value and JSON null clears it. So every nullable member must be an <see cref="Optional{T}"/>, or be one
/// that cannot be empty in the record and therefore keeps its value on null (listed below with the reason).
/// A new <c>*.update</c> command, or a new nullable member, fails here until it decides which it is.
/// </summary>
public sealed class UpdateCommandOptionalTests
{
    private static readonly Assembly[] Modules =
    [
        typeof(FinanceModule).Assembly,
        typeof(SalesModule).Assembly,
        typeof(PurchasingModule).Assembly,
        typeof(CrmModule).Assembly,
        typeof(PaymentsModule).Assembly,
        typeof(ProjectsModule).Assembly,
        typeof(NewDay.Modules.Banking.BankModule).Assembly,
    ];

    /// <summary>Nullable members that keep their value on null, by contract: values the record always has.</summary>
    private static readonly Dictionary<string, string[]> KeepOnNull = new(StringComparer.Ordinal)
    {
        // A party always has a VAT treatment (domestic by default; spec vat-from-item decision 5), so null keeps it; and a
        // blocked flag, which null keeps as for G/L and bank accounts (spec slice-4/parties decision 2). Custom field values
        // (spec slice-4/custom-fields decision 8) are a partial slot: null or left out keeps every value, and a key given as
        // null inside the object clears that one value.
        ["customer.update"] = ["Name", "PostingGroup", "ExpectedVersion", "VatTreatment", "Blocked", "Custom"],
        ["vendor.update"] = ["Name", "PostingGroup", "ExpectedVersion", "VatTreatment", "Blocked", "Custom"],
        ["contact.update"] = ["Name", "ExpectedVersion"],

        // A company bank account always has a name, a G/L account and a blocked flag (spec bank B5).
        ["bank-account.update"] = ["Name", "GlAccount", "Blocked", "ExpectedVersion"],

        // A G/L account always has a name, a category and both flags.
        ["account.update"] = ["Name", "Category", "DirectPosting", "Blocked", "ExpectedVersion"],

        // Spec services J5, J9, J15: a calendar, resource and project always have these; a list given replaces the
        // stored one, so an empty list (not null) clears non-working days, budget lines, resource prices or dimensions.
        ["calendar.update"] = ["Name", "WorkingDays", "HoursPerDay", "NonWorkingDays", "ExpectedVersion"],
        ["resource.update"] = ["Name", "CalendarCode", "Blocked", "ExpectedVersion"],

        // Spec invoice-line-person-names decision 5 (#508): a resource role always has a name.
        ["resource-role.update"] = ["ExpectedVersion"],
        ["project.update"] = ["Name", "Tasks", "Budget", "BillingPlan", "ResourcePrices", "Dimensions", "ExpectedVersion"],
    };

    private static IEnumerable<(string Contract, Type Type)> UpdateCommands() =>
        Modules.SelectMany(a => a.GetTypes())
            .Where(t => typeof(Command).IsAssignableFrom(t) && !t.IsAbstract)
            .Select(t => (Contract: ContractNameAttribute.Of(t), Type: t))
            .Where(c => c.Contract is not null && c.Contract.EndsWith(".update", StringComparison.Ordinal))
            .Select(c => (c.Contract!, c.Type));

    [Fact]
    public void Every_update_command_is_known_here()
    {
        Assert.Equal(KeepOnNull.Keys.Order(StringComparer.Ordinal), UpdateCommands().Select(c => c.Contract).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_nullable_member_of_an_update_command_is_optional_or_keeps_on_null_by_design()
    {
        var nullability = new NullabilityInfoContext();
        var offenders = new List<string>();
        foreach (var (contract, type) in UpdateCommands())
        {
            var keep = KeepOnNull.GetValueOrDefault(contract) ?? [];
            foreach (var parameter in type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First().GetParameters())
            {
                var parameterType = parameter.ParameterType;
                var isOptional = parameterType.IsGenericType && parameterType.GetGenericTypeDefinition() == typeof(Optional<>);
                var isNullable = Nullable.GetUnderlyingType(parameterType) is not null
                    || (!parameterType.IsValueType && nullability.Create(parameter).WriteState == NullabilityState.Nullable);
                if (isNullable && !isOptional && !keep.Contains(parameter.Name, StringComparer.Ordinal))
                {
                    offenders.Add($"{contract}.{parameter.Name}");
                }
            }
        }

        Assert.True(offenders.Count == 0, "Nullable members that are neither Optional<T> nor keep-on-null by design: " + string.Join(", ", offenders));
    }

    [Theory]
    [InlineData("customer.update", "RegistrationNumber", "VatNumber", "Address", "PaymentTermsDays")]
    [InlineData("vendor.update", "RegistrationNumber", "VatNumber", "Address", "PaymentTermsDays")]
    [InlineData("contact.update", "CompanyContactId", "JobTitle", "Email", "Phone", "RegistrationNumber", "Address")]
    [InlineData("calendar.update", "HolidaySet")]
    [InlineData("resource.update", "UserId", "RoleCode")] // RoleCode: #508 decision 5
    [InlineData("project.update", "StartDate", "EndDate")]
    public void The_clearable_members_are_optional(string contract, params string[] members)
    {
        var type = UpdateCommands().Single(c => c.Contract == contract).Type;
        foreach (var member in members)
        {
            var property = type.GetProperty(member) ?? throw new InvalidOperationException($"{contract} has no {member}.");
            Assert.True(property.PropertyType.IsGenericType && property.PropertyType.GetGenericTypeDefinition() == typeof(Optional<>), $"{contract}.{member} must be Optional<T>.");
        }
    }
}

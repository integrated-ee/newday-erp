using System.Collections;
using System.Reflection;
using NewDay.Kernel;
using NewDay.Modules.Crm;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Architecture.Tests;

/// <summary>
/// Spec docs/specs/slice-4/personal-data.md PD1-PD5 (#51): the personal-data inventory. Every member the kernel stores
/// (commands, events, record states, projection and sync-projection states, read-model rows of every shipped module)
/// whose name looks like personal data is classified on purpose: <see cref="PersonalDataAttribute"/> (sealed with its
/// subject's key), <see cref="UnattributedPersonalDataAttribute"/> or <see cref="NotPersonalDataAttribute"/> (each with
/// a reason). The identity module's own types (users and memberships) are increment 3 and left out here.
/// </summary>
public sealed class PersonalDataInventoryTests
{
    /// <summary>Words that make a <c>Name</c>, <c>RegistrationNumber</c> or <c>VatNumber</c> member suspect (on the type's name or as the member's prefix).</summary>
    private static readonly string[] PartyWords =
    [
        "Customer", "Vendor", "Contact", "Person", "Party", "Payer", "Payee", "Counterparty", "Debtor", "Creditor",
        "Recipient", "Sender", "Buyer", "Holder", "Resource", "Employee", "Member", "Invitee", "User",
    ];

    /// <summary>
    /// Member names that hold personal data wherever they appear (exactly, or as the end of the name). Bank account
    /// numbers (IBAN) are not in increment 1: they are looked up by value (spec personal-data, "Not in this increment").
    /// </summary>
    private static readonly string[] PersonalSuffixes =
    [
        "Email", "EmailAddress", "Phone", "PhoneNumber", "Mobile", "Address", "PersonalIdCode", "IdCode", "PersonalCode",
        "DateOfBirth", "BirthDate", "JobTitle", "FirstName", "LastName", "FullName",

        // Added after the merge of integration/2026-12-02 (code review, PD75): the contact details of #248 and the e-mail
        // parties of #93 and #112. "To" is matched as a whole name (see ExactNames), not as an ending: LinkTo or UpTo are
        // not addresses.
        "ContactName", "City", "PostalCode", "Recipient", "Recipients", "Sender", "ReplyTo",

        // Added by docs/specs/invoice-logo-and-address.md (#503): the rest of a customer's address.
        "Street2", "Region",
    ];

    /// <summary>Member names that hold personal data only as the whole name (PD75): an e-mail's <c>To</c>.</summary>
    private static readonly string[] ExactNames = ["To", "Cc", "Bcc"];

    private static readonly Lazy<ModuleCatalog> Catalog = new(() => ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    /// <summary>Every type the kernel stores as JSON for the shipped modules, apart from the identity module's (increment 3).</summary>
    private static Type[] Roots()
    {
        var c = Catalog.Value;
        return c.Commands.Keys
            .Concat(c.Events.Keys)
            .Concat(c.KernelCommands.Keys)
            .Concat(c.KernelEvents.Keys)
            .Concat(c.Records.Values)
            .Concat(c.Projections.Values)
            .Concat(c.SyncProjections.Values)
            .Concat(c.ReadModels.Values.Select(r => r.RowType))
            .Where(t => !IsIdentity(t))
            .Distinct()
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToArray();
    }

    private static bool IsIdentity(Type type) => type.Namespace?.StartsWith("NewDay.Host.Identity", StringComparison.Ordinal) == true;

    [Fact]
    public void PD1_every_member_that_looks_like_personal_data_is_classified()
    {
        // [SCENARIO] PD1: a member named like personal data (an e-mail, a phone, an address, a party's name, a personal
        // ID code, an IBAN) in anything the kernel stores is marked PersonalData, UnattributedPersonalData or
        // NotPersonalData, so no new member of a person's data slips past the inventory unsealed.
        var unclassified = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var root in Roots())
        {
            Walk(root, root.Name, [], (type, property, path) =>
            {
                if (Classification(type, property) is null && IsSuspect(type, property))
                {
                    unclassified.Add($"{path} ({type.FullName}.{property.Name})");
                }
            });
        }

        Assert.True(unclassified.Count == 0, $"Members that look like personal data but are not classified ({unclassified.Count}):\n{string.Join("\n", unclassified)}");
    }

    [Fact]
    public void PD1_the_walk_reaches_the_members_it_must_judge()
    {
        // Guards PD1 against passing on nothing: the walk sees the customer's address, a contact's e-mail and the party
        // snapshot inside a posted invoice, and judges them suspect.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in Roots())
        {
            Walk(root, root.Name, [], (type, property, _) =>
            {
                if (IsSuspect(type, property))
                {
                    seen.Add($"{type.Name}.{property.Name}");
                }
            }, descendIntoClassified: true);
        }

        Assert.Contains("CustomerState.Address", seen);
        Assert.Contains("CustomerState.Street2", seen);
        Assert.Contains("CustomerState.Region", seen);
        Assert.Contains("CustomerState.Name", seen);
        Assert.Contains("ContactState.Email", seen);
        Assert.Contains("PartySnapshot.Name", seen);
        Assert.Contains("SalesInvoicePosted.CustomerName", seen);
        Assert.DoesNotContain(Roots(), IsIdentity);
    }

    [Fact]
    public void PD2_every_personal_data_member_names_a_guid_subject_member_of_its_own_type_and_a_well_formed_kind()
    {
        // [SCENARIO] PD2: the subject member exists on the same type and is a Guid, so the kernel can always find whose
        // key seals the value; the kind has the party-kind form. A Guid? subject is allowed (review M6 of #51, PD57): the
        // value is sealed when the id is set, and a text without a subject is refused (PD58).
        var problems = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (type, property, attribute) in Marked())
        {
            if (!PersonalDataAttribute.IsValidKind(attribute.SubjectKind))
            {
                problems.Add($"{type.FullName}.{property.Name}: kind '{attribute.SubjectKind}' is malformed.");
            }

            var subject = type.GetProperty(attribute.SubjectMember, BindingFlags.Public | BindingFlags.Instance);
            if (subject is null || (subject.PropertyType != typeof(Guid) && subject.PropertyType != typeof(Guid?)))
            {
                problems.Add($"{type.FullName}.{property.Name}: subject member '{attribute.SubjectMember}' is not a Guid or Guid? property of {type.Name}.");
            }
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void PD3_inside_a_personal_data_member_every_member_named_like_personal_data_is_text()
    {
        // [SCENARIO] PD3: only text is sealed; a date of birth or an id code held as a date or a number inside a marked
        // member would stay readable after erasure, so it must be text.
        var problems = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (type, property, _) in Marked())
        {
            foreach (var (inner, innerProperty) in Reachable(property.PropertyType, []))
            {
                if (IsSuspect(inner, innerProperty) && !IsText(innerProperty.PropertyType))
                {
                    problems.Add($"{type.FullName}.{property.Name} -> {inner.Name}.{innerProperty.Name} is {innerProperty.PropertyType.Name}, not text.");
                }
            }
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void PD4_every_exemption_gives_a_reason_and_no_member_has_two_classifications()
    {
        // [SCENARIO] PD4.
        var problems = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var root in Roots())
        {
            Walk(root, root.Name, [], (type, property, path) =>
            {
                var all = Attributes(type, property).ToArray();
                if (all.Length > 1)
                {
                    problems.Add($"{path}: {all.Length} classifications.");
                }

                var reason = all.FirstOrDefault() switch
                {
                    NotPersonalDataAttribute n => n.Reason,
                    UnattributedPersonalDataAttribute u => u.Reason,
                    _ => "n/a",
                };
                if (string.IsNullOrWhiteSpace(reason))
                {
                    problems.Add($"{path}: an exemption without a reason.");
                }
            }, descendIntoClassified: true);
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void PD62_every_stored_member_whose_type_hides_its_content_is_classified()
    {
        // [SCENARIO] PD62 (review minor 7 of #51): PD1 judges members by name, so it cannot see inside a JsonElement, an
        // object or an abstract or interface type (a command's free-form arguments, a polymorphic payload): any of them
        // can carry a person's data under any name. Every such member of a stored type - directly, or as the element of a
        // collection or Optional - must say what it holds: PersonalData, UnattributedPersonalData or NotPersonalData.
        var unclassified = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var root in Roots())
        {
            Walk(root, root.Name, [], (type, property, path) =>
            {
                if (Classification(type, property) is null && HidesContent(property.PropertyType))
                {
                    unclassified.Add($"{path} ({type.FullName}.{property.Name}: {property.PropertyType.Name})");
                }
            });
        }

        Assert.True(unclassified.Count == 0, $"Members whose type hides their content and that are not classified ({unclassified.Count}):\n{string.Join("\n", unclassified)}");
    }

    [Fact]
    public void PD62_the_check_sees_opaque_types_and_passes_plain_ones()
    {
        // Guards PD62 against passing on nothing.
        Assert.True(HidesContent(typeof(System.Text.Json.JsonElement)));
        Assert.True(HidesContent(typeof(System.Text.Json.JsonElement?)));
        Assert.True(HidesContent(typeof(object)));
        Assert.True(HidesContent(typeof(IReadOnlyList<object>)));
        Assert.True(HidesContent(typeof(Event)));
        Assert.True(HidesContent(typeof(IComparable)));
        Assert.True(HidesContent(typeof(IReadOnlyDictionary<string, System.Text.Json.JsonElement>)));
        Assert.False(HidesContent(typeof(string)));
        Assert.False(HidesContent(typeof(IReadOnlyList<string>)));
        Assert.False(HidesContent(typeof(Guid?)));
        Assert.False(HidesContent(typeof(CustomerState)));
        Assert.False(HidesContent(typeof(IReadOnlyList<CustomerState>)));
    }

    /// <summary>
    /// True when a member of this type can hold any content whatever its name: a JSON value or document, <c>object</c>, or
    /// an abstract class or interface - also as the element or value of a collection, an Optional or a nullable.
    /// </summary>
    private static bool HidesContent(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        if (underlying == typeof(object) || underlying.Namespace?.StartsWith("System.Text.Json", StringComparison.Ordinal) == true)
        {
            return true;
        }

        if (underlying == typeof(string) || underlying.IsPrimitive || underlying.IsEnum || (underlying.IsValueType && !underlying.IsGenericType))
        {
            return false;
        }

        if (underlying.IsArray)
        {
            return HidesContent(underlying.GetElementType()!);
        }

        if (underlying.IsGenericType
            && (typeof(IEnumerable).IsAssignableFrom(underlying) || underlying.Name.StartsWith("Optional", StringComparison.Ordinal)))
        {
            return underlying.GetGenericArguments().Any(HidesContent);
        }

        return underlying.IsAbstract || underlying.IsInterface;
    }

    [Theory]
    [InlineData(typeof(CreateCustomer), "Name", "customer", "CustomerId", false)]
    [InlineData(typeof(CreateCustomer), "Address", "customer", "CustomerId", false)]
    [InlineData(typeof(UpdateCustomer), "Address", "customer", "CustomerId", false)]
    [InlineData(typeof(CustomerState), "Name", "customer", "CustomerId", false)]
    [InlineData(typeof(CustomerState), "Address", "customer", "CustomerId", false)]
    [InlineData(typeof(CustomerState), "RegistrationNumber", "customer", "CustomerId", false)]
    [InlineData(typeof(SalesInvoicePosted), "CustomerName", "customer", "CustomerId", true)]
    [InlineData(typeof(SalesInvoicePosted), "Customer", "customer", "CustomerId", true)]
    [InlineData(typeof(VendorState), "Name", "vendor", "VendorId", false)]
    [InlineData(typeof(ContactState), "Name", "contact", "ContactId", false)]
    [InlineData(typeof(ContactState), "Email", "contact", "ContactId", false)]
    [InlineData(typeof(ContactState), "Phone", "contact", "ContactId", false)]
    [InlineData(typeof(ContactState), "Address", "contact", "ContactId", false)]
    public void PD5_the_parties_personal_data_is_sealed_with_the_partys_own_keys(Type type, string member, string kind, string subjectMember, bool document)
    {
        // [SCENARIO] PD5: a private customer's, a sole-trader vendor's and a contact's name and contact details are
        // personal data of that party (decision 1: the subject kind is the party kind of its journal lines). What a
        // posted invoice must keep (its party's name and snapshot) is document data (decision 4); the party record is
        // master data. A classification as "not personal data" would pass PD1 and still be wrong.
        var property = type.GetProperty(member) ?? throw new InvalidOperationException($"{type.Name}.{member} does not exist.");
        var attribute = Assert.IsType<PersonalDataAttribute>(Assert.Single(Attributes(type, property)));
        Assert.Equal((kind, subjectMember, document), (attribute.SubjectKind, attribute.SubjectMember, attribute.Document));
    }

    [Fact]
    public void PD5_the_party_kinds_of_postings_match_the_subject_kinds()
    {
        // A posting's party reference is how the ledger names a person (decision 3): its kind must be the subject kind of
        // the same party's records, so the balance check and the subject read (decisions 5 and 6) find the subject.
        Assert.Equal("customer", SalesStreams.CustomerPartyKind);
        var kinds = Marked().Select(m => m.Attribute.SubjectKind).ToHashSet(StringComparer.Ordinal);
        Assert.Contains(SalesStreams.CustomerPartyKind, kinds);
        Assert.Contains("vendor", kinds);
        Assert.Contains("contact", kinds);
    }

    // --- the walk -------------------------------------------------------------------------------

    private static (Type Type, PropertyInfo Property, PersonalDataAttribute Attribute)[] Marked()
    {
        var found = new Dictionary<string, (Type, PropertyInfo, PersonalDataAttribute)>(StringComparer.Ordinal);
        foreach (var root in Roots())
        {
            Walk(root, root.Name, [], (type, property, _) =>
            {
                if (Classification(type, property) is PersonalDataAttribute attribute)
                {
                    found.TryAdd($"{type.FullName}.{property.Name}", (type, property, attribute));
                }
            }, descendIntoClassified: true);
        }

        return [.. found.Values];
    }

    /// <summary>Calls <paramref name="visit"/> for every public instance property reachable from <paramref name="type"/>.</summary>
    private static void Walk(Type type, string path, HashSet<Type> onPath, Action<Type, PropertyInfo, string> visit, bool descendIntoClassified = false)
    {
        if (!onPath.Add(type))
        {
            return;
        }

        foreach (var property in Properties(type))
        {
            var here = $"{path}.{property.Name}";
            visit(type, property, here);
            if (Classification(type, property) is not null && !descendIntoClassified)
            {
                continue;
            }

            foreach (var inner in Walkable(property.PropertyType))
            {
                Walk(inner, here, onPath, visit, descendIntoClassified);
            }
        }

        onPath.Remove(type);
    }

    private static IEnumerable<(Type Type, PropertyInfo Property)> Reachable(Type type, HashSet<Type> seen)
    {
        foreach (var walkable in Walkable(type))
        {
            if (!seen.Add(walkable))
            {
                continue;
            }

            foreach (var property in Properties(walkable))
            {
                yield return (walkable, property);
                foreach (var inner in Reachable(property.PropertyType, seen))
                {
                    yield return inner;
                }
            }
        }
    }

    private static IEnumerable<PropertyInfo> Properties(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0 && p.Name != "EqualityContract" && p.DeclaringType != typeof(Command) && p.DeclaringType != typeof(Event));

    /// <summary>The product types inside a member type: unwraps nullables, Optional, arrays, lists and dictionary values.</summary>
    private static IEnumerable<Type> Walkable(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        if (underlying == typeof(string) || underlying.IsPrimitive || underlying.IsEnum || underlying == typeof(decimal) || underlying == typeof(Guid)
            || underlying == typeof(DateOnly) || underlying == typeof(DateTimeOffset) || underlying == typeof(DateTime) || underlying == typeof(TimeSpan))
        {
            yield break;
        }

        if (underlying.IsArray)
        {
            foreach (var inner in Walkable(underlying.GetElementType()!))
            {
                yield return inner;
            }

            yield break;
        }

        if (underlying.IsGenericType)
        {
            var arguments = underlying.GetGenericArguments();
            if (typeof(IEnumerable).IsAssignableFrom(underlying) || underlying.Name.StartsWith("Optional", StringComparison.Ordinal))
            {
                foreach (var inner in arguments.SelectMany(Walkable))
                {
                    yield return inner;
                }

                yield break;
            }
        }

        if (underlying.Namespace?.StartsWith("NewDay.", StringComparison.Ordinal) == true && !underlying.IsAbstract)
        {
            yield return underlying;
        }
    }

    private static bool IsText(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        if (underlying == typeof(string))
        {
            return true;
        }

        if (underlying.IsArray)
        {
            return IsText(underlying.GetElementType()!);
        }

        return underlying.IsGenericType
            && (typeof(IEnumerable).IsAssignableFrom(underlying) || underlying.Name.StartsWith("Optional", StringComparison.Ordinal))
            && underlying.GetGenericArguments().All(IsText);
    }

    private static bool IsSuspect(Type type, PropertyInfo property)
    {
        var name = property.Name;
        if (PersonalSuffixes.Any(s => name.EndsWith(s, StringComparison.Ordinal)) || ExactNames.Contains(name, StringComparer.Ordinal))
        {
            return true;
        }

        var partyType = PartyWords.Any(w => type.Name.Contains(w, StringComparison.Ordinal));
        var partyPrefix = PartyWords.Any(w => name.StartsWith(w, StringComparison.Ordinal));
        if (name.EndsWith("Name", StringComparison.Ordinal) && (partyPrefix || (name == "Name" && partyType)))
        {
            return true;
        }

        return (name.EndsWith("RegistrationNumber", StringComparison.Ordinal) || name.EndsWith("VatNumber", StringComparison.Ordinal))
            && (partyType || partyPrefix);
    }

    private static Attribute? Classification(Type type, PropertyInfo property) => Attributes(type, property).FirstOrDefault();

    /// <summary>The classification attributes on the property or on the primary-constructor parameter of the same name.</summary>
    private static IEnumerable<Attribute> Attributes(Type type, PropertyInfo property)
    {
        var onProperty = property.GetCustomAttributes(inherit: false).OfType<Attribute>();
        var onParameter = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .SelectMany(c => c.GetParameters())
            .Where(p => string.Equals(p.Name, property.Name, StringComparison.Ordinal) && p.ParameterType == property.PropertyType)
            .SelectMany(p => p.GetCustomAttributes(inherit: false).OfType<Attribute>());
        return onProperty.Concat(onParameter)
            .Where(a => a is PersonalDataAttribute or UnattributedPersonalDataAttribute or NotPersonalDataAttribute)
            .GroupBy(a => a.GetType())
            .Select(g => g.First());
    }
}

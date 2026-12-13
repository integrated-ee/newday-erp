using NewDay.Modules.Crm;

namespace NewDay.Modules.SalesAssistant;

/// <summary>
/// Who a contact belongs to (decisions 10 and "Target"): a contact linked to a customer, or a person whose company contact
/// is, belongs to that customer (the first in its party list); a contact linked to no customer is a prospect, the company
/// contact when the contact is a person in one. Pure over a contact lookup, so commands and reads map alike.
/// </summary>
internal static class Targets
{
    /// <summary>The customer of a contact, directly or through its company contact; null for a prospect.</summary>
    /// <param name="contact">The contact.</param>
    /// <param name="contacts">Looks a contact up by id.</param>
    public static Guid? CustomerOf(ContactState? contact, Func<Guid, ContactState?> contacts)
    {
        if (contact is null)
        {
            return null;
        }

        if (FirstCustomer(contact) is { } own)
        {
            return own;
        }

        return contact.CompanyContactId is { } company && contacts(company) is { } companyContact ? FirstCustomer(companyContact) : null;
    }

    /// <summary>The target a contact's activity is about: its customer, else the prospect contact; null when unknown.</summary>
    /// <param name="contactId">The contact's id.</param>
    /// <param name="contacts">Looks a contact up by id.</param>
    public static FollowUpTarget? OfContact(Guid? contactId, Func<Guid, ContactState?> contacts)
    {
        if (contactId is not { } id || contacts(id) is not { } contact)
        {
            return null;
        }

        if (CustomerOf(contact, contacts) is { } customer)
        {
            return new FollowUpTarget(TargetKind.Customer, customer);
        }

        var prospect = contact.CompanyContactId is { } company && contacts(company) is not null ? company : contact.ContactId;
        return new FollowUpTarget(TargetKind.Contact, prospect);
    }

    /// <summary>The first customer in the contact's party list, or null.</summary>
    private static Guid? FirstCustomer(ContactState contact) =>
        (contact.Parties ?? [])
            .Where(p => string.Equals(p.Kind, CrmPartyKinds.Customer, StringComparison.Ordinal))
            .Select(p => Guid.TryParse(p.Id, out var id) ? id : (Guid?)null)
            .FirstOrDefault(id => id is not null);
}

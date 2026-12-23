using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// The error codes one party kind raises for its contact details and numbers (spec docs/specs/slice-4/parties.md
/// decisions 2 to 4): <c>customer.*</c> for customers, <c>vendor.*</c> for vendors.
/// </summary>
/// <param name="Kind"><c>customer</c> or <c>vendor</c>: the party kind as <see cref="PartyNumbersRequest"/> and the index name it.</param>
/// <param name="IdArg">The warning argument that names the other party's id, e.g. <c>customerId</c>.</param>
/// <param name="InvalidEmail">The code of an e-mail address that is not one address.</param>
/// <param name="InvalidPhone">The code of a phone number that is not one.</param>
/// <param name="InvalidCountryCode">The code of a country that is not on the list of <see cref="CountryCodes"/>.</param>
/// <param name="InvalidLanguageCode">The code of a language that is not two letters.</param>
/// <param name="InvalidRegistrationNumber">The code of a registration number that fails the core's shape rule.</param>
/// <param name="InvalidVatNumber">The code of a VAT number that fails the core's shape rule.</param>
/// <param name="RegistrationNumberTooLong">The code of a registration number longer than <see cref="PartyDetails.MaxNumberLength"/>.</param>
/// <param name="VatNumberTooLong">The code of a VAT number longer than <see cref="PartyDetails.MaxNumberLength"/>.</param>
/// <param name="DuplicateRegistrationNumber">The warning code of a registration number another party of the kind has.</param>
/// <param name="DuplicateVatNumber">The warning code of a VAT number another party of the kind has.</param>
public sealed record PartyFieldCodes(
    string Kind,
    string IdArg,
    string InvalidEmail,
    string InvalidPhone,
    string InvalidCountryCode,
    string InvalidLanguageCode,
    string InvalidRegistrationNumber,
    string InvalidVatNumber,
    string RegistrationNumberTooLong,
    string VatNumberTooLong,
    string DuplicateRegistrationNumber,
    string DuplicateVatNumber);

/// <summary>
/// Another party of the same kind that has a number, as a duplicate warning names it.
/// </summary>
/// <param name="Id">The other party's id.</param>
/// <param name="Number">The other party's own number (e.g. <c>C-0001</c>), or null when it has none.</param>
public sealed record PartyHolder(Guid Id, string? Number);

/// <summary>
/// The country-neutral rules of a party's contact details and numbers, shared by customers and vendors (spec
/// docs/specs/slice-4/parties.md decisions 2 to 4): trimming and normalising, the shape checks, the format check through
/// <see cref="PartySlots.Numbers"/>, and the duplicate warnings. Pure functions of their input and reads.
/// </summary>
public static class PartyDetails
{
    /// <summary>The longest e-mail address accepted (RFC 5321 path limit).</summary>
    public const int MaxEmailLength = 254;

    /// <summary>The longest phone number accepted, in characters.</summary>
    public const int MaxPhoneLength = 30;

    /// <summary>The fewest digits a phone number has.</summary>
    public const int MinPhoneDigits = 5;

    /// <summary>The longest registration or VAT number accepted, after trimming (review of #248).</summary>
    public const int MaxNumberLength = 50;

    /// <summary>A new field's text as stored: trimmed, blank is null (decision 2).</summary>
    /// <param name="value">The text, or null.</param>
    public static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>
    /// The comparison key of a registration or VAT number (decision 4): without white space and <c>. - /</c>, upper case;
    /// null for none. <c>ee 100-000-001</c> and <c>EE100000001</c> have the same key.
    /// </summary>
    /// <param name="number">The number, or null.</param>
    public static string? Key(string? number)
    {
        if (number is null)
        {
            return null;
        }

        var key = new string(number.Where(ch => !char.IsWhiteSpace(ch) && ch is not '.' and not '-' and not '/').ToArray()).ToUpperInvariant();
        return key.Length == 0 ? null : key;
    }

    /// <summary>
    /// True when <paramref name="email"/> (trimmed) is one address: no white space, exactly one <c>@</c> with a non-empty
    /// part before it and after it a domain of at least two non-empty labels separated by dots, at most
    /// <see cref="MaxEmailLength"/> characters.
    /// </summary>
    /// <param name="email">The trimmed address.</param>
    public static bool IsEmail(string email)
    {
        ArgumentNullException.ThrowIfNull(email);
        if (email.Length > MaxEmailLength || email.Any(char.IsWhiteSpace))
        {
            return false;
        }

        var at = email.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0 || email.IndexOf('@', at + 1) >= 0)
        {
            return false;
        }

        var labels = email[(at + 1)..].Split('.');
        return labels.Length >= 2 && labels.All(l => l.Length > 0) && !email.Contains(',', StringComparison.Ordinal) && !email.Contains(';', StringComparison.Ordinal);
    }

    /// <summary>
    /// True when <paramref name="phone"/> (trimmed) has only digits, spaces and <c>+ ( ) - . /</c>, a <c>+</c> only as its
    /// first character, at least <see cref="MinPhoneDigits"/> digits and at most <see cref="MaxPhoneLength"/> characters.
    /// </summary>
    /// <param name="phone">The trimmed phone number.</param>
    public static bool IsPhone(string phone)
    {
        ArgumentNullException.ThrowIfNull(phone);
        if (phone.Length > MaxPhoneLength)
        {
            return false;
        }

        for (var i = 0; i < phone.Length; i++)
        {
            var ch = phone[i];
            var allowed = char.IsAsciiDigit(ch) || ch is ' ' or '(' or ')' or '-' or '.' or '/' || (ch == '+' && i == 0);
            if (!allowed)
            {
                return false;
            }
        }

        return phone.Count(char.IsAsciiDigit) >= MinPhoneDigits;
    }

    /// <summary>True when <paramref name="code"/> is two ASCII letters, any case (ISO 3166-1 alpha-2 or ISO 639-1 shape).</summary>
    /// <param name="code">The trimmed code.</param>
    public static bool IsTwoLetters(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        return code.Length == 2 && char.IsAsciiLetter(code[0]) && char.IsAsciiLetter(code[1]);
    }

    /// <summary>
    /// The core's shape rule of a registration or VAT number (decision 3; every tax or register number has a digit): at
    /// least one digit and only letters, digits, spaces and <c>. - /</c>.
    /// </summary>
    /// <param name="number">The number.</param>
    public static bool HasNumberShape(string number)
    {
        ArgumentNullException.ThrowIfNull(number);
        return number.Any(char.IsDigit) && number.All(ch => char.IsLetterOrDigit(ch) || ch is ' ' or '.' or '-' or '/');
    }

    /// <summary>
    /// Normalises the contact fields a command gives and adds an error for each that is not valid (decision 2). Each
    /// argument is the given text, or null when not given / cleared; the result has the stored value of each (trimmed,
    /// country upper case, language lower case, blank null).
    /// </summary>
    /// <param name="codes">The kind's codes.</param>
    /// <param name="email">The given e-mail address.</param>
    /// <param name="phone">The given phone number.</param>
    /// <param name="countryCode">The given country.</param>
    /// <param name="languageCode">The given language.</param>
    /// <param name="reads">The command's reads, for the codes modules add (<see cref="CountryCodes.AddCountryCodes"/>).</param>
    /// <param name="errors">Where errors go.</param>
    /// <param name="phoneRule">The kind's own phone rule (the trimmed phone to its error, or null when valid), instead of the
    /// shared one; vendors keep theirs (review of #248).</param>
    /// <param name="storedCountry">The party's country now, or null: given again, it is not checked, so a party stored with a
    /// code that is not on the list can still be saved (#903).</param>
    public static (string? Email, string? Phone, string? CountryCode, string? LanguageCode) CheckContact(
        PartyFieldCodes codes, string? email, string? phone, string? countryCode, string? languageCode, IReadContext reads, List<TypedError> errors, Func<string, TypedError?>? phoneRule = null, string? storedCountry = null)
    {
        ArgumentNullException.ThrowIfNull(codes);
        ArgumentNullException.ThrowIfNull(reads);
        ArgumentNullException.ThrowIfNull(errors);
        var e = Trimmed(email);
        if (e is not null && !IsEmail(e))
        {
            errors.Add(new TypedError(codes.InvalidEmail, $"'{e}' is not one e-mail address of the form name@example.com.", "email", "email-format"));
        }

        var p = Trimmed(phone);
        if (p is not null && phoneRule is not null)
        {
            if (phoneRule(p) is { } phoneError)
            {
                errors.Add(phoneError);
            }
        }
        else if (p is not null && !IsPhone(p))
        {
            errors.Add(new TypedError(
                codes.InvalidPhone,
                FormattableString.Invariant($"'{p}' is not a phone number: digits, spaces and + ( ) - . / only, + only first, at least {MinPhoneDigits} digits, at most {MaxPhoneLength} characters."),
                "phone",
                "phone-format"));
        }

        var c = Trimmed(countryCode)?.ToUpperInvariant();
        if (c is not null && c != storedCountry && !CountryCodes.IsKnown(c, reads.Context.Company, reads))
        {
            var instead = CountryCodes.Instead(c);
            errors.Add(new TypedError(
                codes.InvalidCountryCode,
                $"'{Trimmed(countryCode)}' is not a two-letter country code of ISO 3166-1{(instead is null ? "" : $"; the code is {instead}")}.",
                "countryCode",
                "iso-3166-alpha-2",
                args: ErrorArgs.Of(("instead", instead))));
        }

        var l = Trimmed(languageCode);
        if (l is not null && !IsTwoLetters(l))
        {
            errors.Add(new TypedError(codes.InvalidLanguageCode, $"'{l}' is not a two-letter language code (ISO 639-1).", "languageCode", "iso-639-1"));
        }

        return (e, p, c, l?.ToLowerInvariant());
    }

    /// <summary>
    /// The next command for a country change refused because of the party's stored registration number (review of #441,
    /// M3): the same update with the corrected registration number and the country together.
    /// </summary>
    /// <param name="updateCommand">The kind's update command, e.g. <c>customer.update</c>.</param>
    public static SuggestedCommand CorrectRegistrationWithCountry(string updateCommand) => new(
        updateCommand,
        "Change the country together with the registration number it needs: give both registrationNumber and countryCode in one update.");

    /// <summary>
    /// The longest registration number given to <see cref="PartySlots.RegistrationNumberForm"/>, after trimming: four times
    /// <see cref="MaxNumberLength"/>, so a localization's form may remove spacing but is never handed unbounded text.
    /// </summary>
    public const int MaxRawNumberLength = 4 * MaxNumberLength;

    /// <summary>
    /// The registration number a command gives, in the form it is checked and stored in (spec
    /// docs/specs/registration-normalisation.md decision 1): trimmed (blank is none), then the answer of
    /// <see cref="PartySlots.RegistrationNumberForm"/>, asked with the party's country after the command; a blank answer is
    /// none. The slot is never asked about a blank number; a trimmed number over <see cref="MaxRawNumberLength"/> is refused
    /// as too long (<see cref="PartyFieldCodes.RegistrationNumberTooLong"/>) without asking it, and the result is null.
    /// When <paramref name="askSlot"/> is false (the command's country was refused, so there is no country to ask with) the
    /// trimmed number is returned unasked.
    /// </summary>
    /// <param name="codes">The kind's codes (for the party kind).</param>
    /// <param name="countryCode">The party's country after the command (upper case), or null.</param>
    /// <param name="registrationNumber">The registration number the command gives, or null.</param>
    /// <param name="reads">The read context.</param>
    /// <param name="errors">Where the too-long error goes.</param>
    /// <param name="askSlot">False to skip the slot.</param>
    public static string? RegistrationNumberForm(PartyFieldCodes codes, string? countryCode, string? registrationNumber, IReadContext reads, List<TypedError> errors, bool askSlot = true)
    {
        ArgumentNullException.ThrowIfNull(codes);
        ArgumentNullException.ThrowIfNull(reads);
        ArgumentNullException.ThrowIfNull(errors);
        if (Trimmed(registrationNumber) is not { } trimmed)
        {
            return null;
        }

        if (trimmed.Length > MaxRawNumberLength)
        {
            errors.Add(TooLong(codes.RegistrationNumberTooLong, "registration number", "registrationNumber"));
            return null;
        }

        if (!askSlot)
        {
            return trimmed;
        }

        var request = new PartyRegistrationNumberRequest(reads.Context.Company, codes.Kind, countryCode, trimmed);
        return Trimmed(reads.Provide(PartySlots.RegistrationNumberForm, request));
    }

    /// <summary>
    /// The stored registration number in the form of a new country (spec registration-normalisation decision 1, RG7a): an
    /// update that gives a country but no number asks <see cref="PartySlots.RegistrationNumberForm"/> again with the stored
    /// number, and checks the answer as a given number (the raw and the answer's length cap, the core shape rule); a
    /// problem is raised on <c>countryCode</c>, as the format check raises one for a country-only change (parties P22), with
    /// <see cref="CorrectRegistrationWithCountry"/> as its next command.
    /// </summary>
    /// <param name="codes">The kind's codes.</param>
    /// <param name="countryCode">The party's new country (upper case), or null.</param>
    /// <param name="storedRegistrationNumber">The stored registration number, or null.</param>
    /// <param name="reads">The read context.</param>
    /// <param name="errors">Where errors go.</param>
    /// <param name="updateCommand">The kind's update command, for the next command.</param>
    public static string? RegistrationNumberForNewCountry(
        PartyFieldCodes codes, string? countryCode, string? storedRegistrationNumber, IReadContext reads, List<TypedError> errors, string updateCommand)
    {
        ArgumentNullException.ThrowIfNull(errors);
        var own = new List<TypedError>();
        var answer = RegistrationNumberForm(codes, countryCode, storedRegistrationNumber, reads, own);
        CheckNumberShape(codes, answer, null, own);
        var next = CorrectRegistrationWithCountry(updateCommand);
        errors.AddRange(own.Select(e => new TypedError(e.Code, e.Message, "countryCode", e.Rule, next, e.Args)));
        return answer;
    }

    /// <summary>
    /// The length cap (at most <see cref="MaxNumberLength"/> characters after trimming) and then the core's shape rule for
    /// the numbers a command gives (decision 3). Each argument is the given number, or null when not given or cleared.
    /// Returns false when one was refused.
    /// </summary>
    /// <param name="codes">The kind's codes.</param>
    /// <param name="registrationNumber">The given registration number.</param>
    /// <param name="vatNumber">The given VAT number.</param>
    /// <param name="errors">Where errors go.</param>
    public static bool CheckNumberShape(PartyFieldCodes codes, string? registrationNumber, string? vatNumber, List<TypedError> errors)
    {
        ArgumentNullException.ThrowIfNull(codes);
        ArgumentNullException.ThrowIfNull(errors);
        var ok = true;
        if (Trimmed(registrationNumber) is { Length: > MaxNumberLength })
        {
            errors.Add(TooLong(codes.RegistrationNumberTooLong, "registration number", "registrationNumber"));
            ok = false;
        }
        else if (Trimmed(registrationNumber) is { } registration && !HasNumberShape(registration))
        {
            errors.Add(new TypedError(
                codes.InvalidRegistrationNumber,
                $"'{registration}' is not a registration number: it needs a digit and only letters, digits, spaces and . - /.",
                "registrationNumber",
                "number-shape"));
            ok = false;
        }

        if (Trimmed(vatNumber) is { Length: > MaxNumberLength })
        {
            errors.Add(TooLong(codes.VatNumberTooLong, "VAT number", "vatNumber"));
            ok = false;
        }
        else if (Trimmed(vatNumber) is { } vat && !HasNumberShape(vat))
        {
            errors.Add(new TypedError(
                codes.InvalidVatNumber,
                $"'{vat}' is not a VAT number: it needs a digit and only letters, digits, spaces and . - /.",
                "vatNumber",
                "number-shape"));
            ok = false;
        }

        return ok;
    }

    /// <summary>
    /// The localizations' format check (<see cref="PartySlots.Numbers"/>, decision 3), with the party's country and
    /// numbers after the command. A problem is raised on the number's field when <paramref name="gaveRegistration"/> /
    /// <paramref name="gaveVat"/> says the command gave that number, else on <c>countryCode</c> when
    /// <paramref name="changedCountry"/>; otherwise (a number the party already had, the country unchanged) it is not raised.
    /// </summary>
    /// <param name="codes">The kind's codes.</param>
    /// <param name="countryCode">The country after the command (upper case), or null.</param>
    /// <param name="registrationNumber">The registration number after the command, or null.</param>
    /// <param name="vatNumber">The VAT number after the command, or null.</param>
    /// <param name="gaveRegistration">True when the command gave the registration number (a create gives every member).</param>
    /// <param name="gaveVat">True when the command gave the VAT number.</param>
    /// <param name="changedCountry">True when the command changed the country (a create sets it).</param>
    /// <param name="reads">The read context.</param>
    /// <param name="errors">Where errors go.</param>
    /// <param name="countryChangeSuggestion">The next command of a registration number problem raised on <c>countryCode</c>
    /// (a country-only change refused because of the stored number), or null for none.</param>
    public static void CheckNumberFormats(
        PartyFieldCodes codes,
        string? countryCode,
        string? registrationNumber,
        string? vatNumber,
        bool gaveRegistration,
        bool gaveVat,
        bool changedCountry,
        IReadContext reads,
        List<TypedError> errors,
        SuggestedCommand? countryChangeSuggestion = null)
    {
        ArgumentNullException.ThrowIfNull(codes);
        ArgumentNullException.ThrowIfNull(reads);
        ArgumentNullException.ThrowIfNull(errors);
        var request = new PartyNumbersRequest(reads.Context.Company, codes.Kind, countryCode, Trimmed(registrationNumber), Trimmed(vatNumber));
        foreach (var problem in reads.Provide(PartySlots.Numbers, request))
        {
            var gave = problem.Number == PartyNumber.RegistrationNumber ? gaveRegistration : gaveVat;
            var field = gave
                ? problem.Number == PartyNumber.RegistrationNumber ? "registrationNumber" : "vatNumber"
                : changedCountry ? "countryCode" : null;
            if (field is not null)
            {
                var next = field == "countryCode" && problem.Number == PartyNumber.RegistrationNumber ? countryChangeSuggestion : null;
                errors.Add(new TypedError(problem.Code, problem.Message, field, problem.Rule, next));
            }
        }
    }

    /// <summary>
    /// The duplicate warnings (decision 4): one per other party in <paramref name="registrationHolders"/> and
    /// <paramref name="vatHolders"/> (at most <see cref="PartyNumberIndex.MaxHolders"/> each), in the order of their own
    /// numbers (parties without one last), registration numbers first.
    /// </summary>
    /// <param name="codes">The kind's codes.</param>
    /// <param name="registrationHolders">The other parties with the same registration number key.</param>
    /// <param name="vatHolders">The other parties with the same VAT number key.</param>
    public static IReadOnlyList<TypedError> DuplicateWarnings(PartyFieldCodes codes, IReadOnlyList<PartyHolder> registrationHolders, IReadOnlyList<PartyHolder> vatHolders)
    {
        ArgumentNullException.ThrowIfNull(codes);
        ArgumentNullException.ThrowIfNull(registrationHolders);
        ArgumentNullException.ThrowIfNull(vatHolders);
        return
        [
            .. InNumberOrder(registrationHolders).Select(h => Warning(codes, h, codes.DuplicateRegistrationNumber, "registration number", "registrationNumber", "unique-registration-number")),
            .. InNumberOrder(vatHolders).Select(h => Warning(codes, h, codes.DuplicateVatNumber, "VAT number", "vatNumber", "unique-vat-number")),
        ];
    }

    private static TypedError TooLong(string code, string what, string field) => new(
        code,
        FormattableString.Invariant($"The {what} can be at most {MaxNumberLength} characters long."),
        field,
        "max-length",
        args: ErrorArgs.Of(("max", MaxNumberLength.ToString(System.Globalization.CultureInfo.InvariantCulture))));

    private static IEnumerable<PartyHolder> InNumberOrder(IEnumerable<PartyHolder> holders) => holders
        .OrderBy(h => h.Number is null)
        .ThenBy(h => h.Number?.Length ?? 0)
        .ThenBy(h => h.Number, StringComparer.Ordinal)
        .ThenBy(h => h.Id);

    // By number and id only, never the name: the caller may not read the other party (review of #248, decision 4).
    private static TypedError Warning(PartyFieldCodes codes, PartyHolder holder, string code, string what, string field, string rule) => new(
        code,
        holder.Number is null ? $"Another {codes.Kind} already has this {what}." : $"{Capital(codes.Kind)} {holder.Number} already has this {what}.",
        field,
        rule,
        args: ErrorArgs.Of(("number", holder.Number), (codes.IdArg, holder.Id.ToString("D"))));

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}

using NewDay.Kernel;

namespace NewDay.Modules.SalesAssistant;

/// <summary>
/// The stable error codes of the sales assistant (docs/specs/sales-assistant.md). Never rename or reuse a shipped code.
/// Handlers also pass on <c>customer.not-found</c> (sales), <c>contact.not-found</c> and <c>interaction.not-found</c>
/// (CRM) and the kernel's codes.
/// </summary>
public static class FollowUpErrors
{
    /// <summary>A sales account's owner is not a member of the company (SA4, SA5). Field <c>ownerId</c>.</summary>
    [Text("en", "The salesperson is not a member of this company.")]
    [Text("et", "Müügiesindaja ei ole selle ettevõtte liige.")]
    [NextStep("en", "Choose a person who is a member of the company.")]
    [NextStep("et", "Vali isik, kes on ettevõtte liige.")]
    public const string AccountOwnerNotMember = "sales-account.owner-not-member";

    /// <summary>The settings are saved by a person only (SA9). Rule <c>person-required</c>.</summary>
    [Text("en", "Only a signed-in person saves the sales assistant settings; an agent may simulate them.")]
    [Text("et", "Müügiabi seaded salvestab ainult sisse loginud isik; agent võib neid simuleerida.")]
    public const string PersonOnly = "follow-up.person-only";

    /// <summary>A setting is out of range (SA10, SA11). Field <c>settings.{member}</c>.</summary>
    [Text("en", "This setting is not valid.")]
    [Text("et", "See seade ei sobi.")]
    [NextStep("en", "Correct the setting and save again.")]
    [NextStep("et", "Paranda seadet ja salvesta uuesti.")]
    public const string SettingsInvalid = "follow-up.settings-invalid";

    /// <summary>A bookkeeping record of the module is not restored (SA13). Field <c>record</c>.</summary>
    [Text("en", "This sales assistant record is not set back to an earlier version.")]
    [Text("et", "Seda müügiabi kirjet ei taastata varasemaks versiooniks.")]
    [NextStep("en", "Save the settings again, or act on the follow-ups with their own commands.")]
    [NextStep("et", "Salvesta seaded uuesti või kasuta järelkontaktide enda käske.")]
    public const string RestoreNotAllowed = "follow-up.restore-not-allowed";

    /// <summary>The feature is off (SA52).</summary>
    [Text("en", "The sales assistant is off for this company.")]
    [Text("et", "Müügiabi on selles ettevõttes välja lülitatud.")]
    [NextStep("en", "Turn it on in the sales assistant settings.")]
    [NextStep("et", "Lülita see sisse müügiabi seadetes.")]
    public const string Disabled = "follow-up.disabled";

    /// <summary>The company takes its list from another source (SA50): the built-in input skips.</summary>
    [Text("en", "The company records its follow-ups from another source.")]
    [Text("et", "Ettevõte salvestab järelkontaktid teisest allikast.")]
    public const string OutsideSource = "follow-up.outside-source";

    /// <summary>The activity read model has a fold error or another version (SA56).</summary>
    [Text("en", "The sales activity is not up to date; the follow-ups cannot be computed now.")]
    [Text("et", "Müügitegevuse andmed pole ajakohased; järelkontakte ei saa praegu arvutada.")]
    [NextStep("en", "Try again later; if it persists, rebuild the read model.")]
    [NextStep("et", "Proovi hiljem uuesti; kui see kordub, ehita lugemismudel uuesti.")]
    public const string ActivityNotReady = "follow-up.activity-not-ready";

    /// <summary>More than 5000 signals (SA49). Field <c>signals</c>.</summary>
    [Text("en", "A record carries at most {max:number} signals.")]
    [Text("et", "Salvestuses võib olla kuni {max:number} signaali.")]
    public const string TooManySignals = "follow-up.too-many-signals";

    /// <summary>The record's day is before the last run (SA48). Field <c>asOf</c>.</summary>
    [Text("en", "The day is before the last recorded day.")]
    [Text("et", "Päev on enne viimati salvestatud päeva.")]
    public const string AsOfBeforeLast = "follow-up.as-of-before-last";

    /// <summary>The record's day is more than one day after the kernel's date (SA48). Field <c>asOf</c>.</summary>
    [Text("en", "The day is more than one day ahead.")]
    [Text("et", "Päev on rohkem kui ühe päeva võrra ees.")]
    public const string AsOfInFuture = "follow-up.as-of-in-future";

    /// <summary>Two signals of one key (SA49). Field <c>signals[i]</c>.</summary>
    [Text("en", "Two signals have the same target, kind and subject.")]
    [Text("et", "Kahel signaalil on sama sihtmärk, liik ja teema.")]
    public const string DuplicateSignal = "follow-up.duplicate-signal";

    /// <summary>A signal's subject is missing, extra or not of the books (SA49). Field <c>signals[i].subjectId</c> or <c>.subjectKey</c>.</summary>
    [Text("en", "The signal's subject is not valid for its kind.")]
    [Text("et", "Signaali teema ei sobi selle liigiga.")]
    public const string SubjectInvalid = "follow-up.subject-invalid";

    /// <summary>A signal's target kind does not fit its kind (a prospect has only opportunity signals). Field <c>signals[i].target.kind</c>.</summary>
    [Text("en", "This kind of signal is not about a contact.")]
    [Text("et", "Seda liiki signaal ei ole kontakti kohta.")]
    public const string TargetInvalid = "follow-up.target-invalid";

    /// <summary>A score outside 0 to 1000 (SA49). Field <c>signals[i].score</c>.</summary>
    [Text("en", "A score is 0 to 1000.")]
    [Text("et", "Skoor on 0 kuni 1000.")]
    public const string ScoreInvalid = "follow-up.score-invalid";

    /// <summary>A signal's owner is not a member (SA49). Field <c>signals[i].ownerId</c>.</summary>
    [Text("en", "The salesperson is not a member of this company.")]
    [Text("et", "Müügiesindaja ei ole selle ettevõtte liige.")]
    public const string OwnerNotMember = "follow-up.owner-not-member";

    /// <summary>A signal's facts are of another kind or differ from the books (SA49). Field <c>signals[i].facts</c>.</summary>
    [Text("en", "The signal's facts do not fit its kind or the books.")]
    [Text("et", "Signaali faktid ei sobi selle liigi või raamatupidamisega.")]
    public const string FactsInvalid = "follow-up.facts-invalid";

    /// <summary>No source (SA49). Field <c>source</c>.</summary>
    [Text("en", "A record names its source.")]
    [Text("et", "Salvestus peab nimetama allika.")]
    public const string SourceRequired = "follow-up.source-required";

    /// <summary>The external reference is not a label (SA49). Field <c>externalRef</c>.</summary>
    [Text("en", "The external reference is 1 to 200 of A-Z a-z 0-9 . _ : -.")]
    [Text("et", "Väline viide on 1 kuni 200 märki A-Z a-z 0-9 . _ : -.")]
    public const string ExternalRefInvalid = "follow-up.external-ref-invalid";

    /// <summary>The source is not the company's record source (SA51). Field <c>source</c>.</summary>
    [Text("en", "The company does not take its follow-ups from this source.")]
    [Text("et", "Ettevõte ei võta järelkontakte sellest allikast.")]
    [NextStep("en", "Set the record source in the sales assistant settings.")]
    [NextStep("et", "Määra allikas müügiabi seadetes.")]
    public const string SourceNotConfigured = "follow-up.source-not-configured";

    /// <summary>Warning: signals muted by feedback were ignored (SA50, decision 13).</summary>
    [Text("en", "{count:number} signals were ignored: people's feedback mutes them.")]
    [Text("et", "{count:number} signaali jäeti kõrvale: inimeste tagasiside vaigistab need.")]
    public const string MutedIgnored = "follow-up.muted-ignored";

    /// <summary>Follow-ups of several targets in one done (SA60). Field <c>followUpIds</c>.</summary>
    [Text("en", "The follow-ups are about different customers.")]
    [Text("et", "Järelkontaktid on eri klientide kohta.")]
    public const string DifferentTargets = "follow-up.different-targets";

    /// <summary>The follow-up is not open (SA61). Field <c>followUpIds[i]</c>.</summary>
    [Text("en", "The follow-up is not open.")]
    [Text("et", "Järelkontakt ei ole avatud.")]
    public const string NotOpen = "follow-up.not-open";

    /// <summary>There is no such follow-up (SA61).</summary>
    [Text("en", "There is no such follow-up.")]
    [Text("et", "Sellist järelkontakti pole.")]
    public const string NotFound = "follow-up.not-found";

    /// <summary>The interaction is a task (SA61). Field <c>interactionId</c>.</summary>
    [Text("en", "Only a call, meeting or email completes a follow-up.")]
    [Text("et", "Järelkontakti lõpetab ainult kõne, kohtumine või e-kiri.")]
    public const string InteractionKindInvalid = "follow-up.interaction-kind-invalid";

    /// <summary>The interaction is not with the follow-ups' target (SA61). Field <c>interactionId</c>.</summary>
    [Text("en", "The interaction is not with this customer.")]
    [Text("et", "Suhtlus ei ole selle kliendiga.")]
    public const string InteractionNotOfTarget = "follow-up.interaction-not-of-target";

    /// <summary>The interaction happened before the follow-up was opened (SA61). Field <c>interactionId</c>.</summary>
    [Text("en", "The interaction happened before the follow-up was opened.")]
    [Text("et", "Suhtlus toimus enne järelkontakti avamist.")]
    public const string InteractionTooOld = "follow-up.interaction-too-old";

    /// <summary>Another person's or an unassigned follow-up without <c>crm.manage</c> (SA63).</summary>
    [Text("en", "This follow-up is on another salesperson's list.")]
    [Text("et", "See järelkontakt on teise müügiesindaja nimekirjas.")]
    public const string NotYours = "follow-up.not-yours";

    /// <summary>A snooze not after today (SA65). Field <c>until</c>.</summary>
    [Text("en", "Snooze until a later day.")]
    [Text("et", "Lükka edasi hilisemale päevale.")]
    public const string SnoozeNotInFuture = "follow-up.snooze-not-in-future";

    /// <summary>A snooze more than 365 days ahead (SA65). Field <c>until</c>.</summary>
    [Text("en", "A snooze lasts at most 365 days.")]
    [Text("et", "Edasilükkamine kestab kuni 365 päeva.")]
    public const string SnoozeTooLong = "follow-up.snooze-too-long";

    /// <summary>Reopen of an open follow-up that is not snoozed (SA69). Field <c>followUpId</c>.</summary>
    [Text("en", "The follow-up is open and not snoozed.")]
    [Text("et", "Järelkontakt on avatud ega ole edasi lükatud.")]
    public const string NotClosed = "follow-up.not-closed";

    /// <summary>Reopen of a resolved follow-up (SA70). Field <c>followUpId</c>.</summary>
    [Text("en", "A follow-up whose reason went away is not reopened.")]
    [Text("et", "Lahenenud järelkontakti ei avata uuesti.")]
    public const string ResolvedNotReopenable = "follow-up.resolved-not-reopenable";

    /// <summary>Reopen of an older episode (SA71). Field <c>followUpId</c>.</summary>
    [Text("en", "A newer follow-up of the same kind and subject exists; only it can be reopened.")]
    [Text("et", "Samast liigist ja teemal on uuem järelkontakt; uuesti saab avada ainult selle.")]
    [NextStep("en", "Reopen the newest follow-up of the same kind and subject instead.")]
    [NextStep("et", "Ava uuesti hoopis sama liigi ja teema uusim järelkontakt.")]
    public const string Superseded = "follow-up.superseded";

    /// <summary>More than 5000 open follow-ups for one read.</summary>
    [Text("en", "The company has more than {max:number} open follow-ups; this read cannot list them all.")]
    [Text("et", "Ettevõttel on üle {max:number} avatud järelkontakti; seda nimekirja ei saa kõiki näidata.")]
    public const string ListTooLarge = "follow-up.list-too-large";

    /// <summary>
    /// A gathering's read of one category (quotes, open items, contacts, ...) holds more than the read covers: the built-in
    /// run records nothing that day and the preview is refused (review of #743, M3).
    /// </summary>
    [Text("en", "The books hold more {category} than one follow-up run reads (at most {max:number}); nothing is recorded.")]
    [Text("et", "Raamatutes on rohkem kirjeid ({category}) kui üks järelkontaktide arvutus loeb (kuni {max:number}); midagi ei salvestatud.")]
    [NextStep("en", "Record the follow-ups from another source, or ask for the read limit to be raised.")]
    [NextStep("et", "Salvesta järelkontaktid teisest allikast või palu lugemispiiri tõsta.")]
    public const string TooMuchHistory = "follow-up.too-much-history";
}

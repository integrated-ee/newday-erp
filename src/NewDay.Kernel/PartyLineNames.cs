namespace NewDay.Kernel;

/// <summary>
/// Reads the name of a journal line's party for display (ADR 0024, <see cref="JournalLineText"/>): the ledger names the
/// party by its <see cref="PartyRef"/> only, and the name comes from the fact the modules' line explainers state about
/// the line (<see cref="JournalLineText.PartyNameFact"/>), the resolution explain uses, out of the posting command's
/// events as the caller holds them now (opened, so an erased party reads as the placeholder). Display only: nothing it
/// returns is written into an entry, event or audit record. Pure.
/// </summary>
public static class PartyLineNames
{
    /// <summary>The name of the line's party, or null when the line has no party or no explainer names it.</summary>
    /// <param name="catalog">The installed modules.</param>
    /// <param name="context">The line, its entry, the posting command's audit record and events.</param>
    /// <exception cref="InvalidOperationException">A line explainer failed.</exception>
    public static string? Of(ModuleCatalog catalog, LineExplainContext context)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(context);
        if (context.Line.Party is null)
        {
            return null;
        }

        foreach (var explainer in catalog.LineExplainers)
        {
            IEnumerable<ExplainFact> facts;
            try
            {
                facts = [.. explainer.Explain(context) ?? []];
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw new InvalidOperationException(
                    $"Line explainer {explainer.GetType().FullName} failed on line {context.LineIndex} of journal entry {context.Entry.Sequence}: {e.Message}", e);
            }

            if (JournalLineText.PartyName(facts) is { } name)
            {
                return name;
            }
        }

        return null;
    }

    /// <summary>
    /// The display texts of the lines of a step's journal entries (simulated, executed or a stored duplicate), by entry
    /// and line: each line's stored text, followed by its party's name when it has one. The step's events are explained
    /// as the posting command's events; its audit record is the one the step gets (or got) in <paramref name="context"/>,
    /// with what the step knows (no commit time, reads or evidence: line explainers read the company, the entry and the
    /// events only). A name is display only, so it never fails the result: when a line explainer throws, the line keeps
    /// its stored text and the failure goes to <paramref name="onFailure"/> (a committed command must not answer an
    /// error, nor every retry of it). Explain, by contrast, names the failing explainer (<see cref="Of"/>).
    /// </summary>
    /// <param name="catalog">The installed modules.</param>
    /// <param name="context">The context the plan ran in.</param>
    /// <param name="planId">The plan's id.</param>
    /// <param name="stepIndex">The step's position in the plan, from 0.</param>
    /// <param name="step">The step.</param>
    /// <param name="onFailure">Told of each line explainer failure (to log it); null to ignore it.</param>
    public static IReadOnlyList<IReadOnlyList<string?>> Texts(ModuleCatalog catalog, CommandContext context, Guid planId, int stepIndex, StepResult step, Action<Exception>? onFailure = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(step);
        var texts = step.JournalEntries.Select(e => (IReadOnlyList<string?>)[.. e.Lines.Select(l => l.Description)]).ToArray();
        if (catalog.LineExplainers.Count == 0 || !step.JournalEntries.Any(e => e.Lines.Any(l => l.Party is not null)))
        {
            return texts;
        }

        var command = step.Command;
        var commandName = catalog.CommandName(command.GetType()) ?? ContractNameAttribute.Of(command.GetType()) ?? command.GetType().Name;
        var audit = new AuditRecord(
            planId,
            stepIndex,
            command.CommandId,
            commandName,
            command,
            context.Tenant,
            context.Company,
            context.Actor,
            context.OnBehalfOf,
            context.CorrelationId,
            default,
            Provenance.None,
            [],
            [],
            [.. step.Numbers]);
        IReadOnlyList<RecordedEvent> events = [.. step.Events.Select((e, i) => new RecordedEvent(
            e.Stream,
            0,
            i,
            command.CommandId,
            catalog.EventName(e.Event.GetType()) ?? e.Event.GetType().Name,
            e.Event,
            default))];
        for (var j = 0; j < step.JournalEntries.Count; j++)
        {
            var entry = new PostedEntry(0, command.CommandId, step.JournalEntries[j]);
            var lines = new string?[entry.Entry.Lines.Count];
            for (var i = 0; i < lines.Length; i++)
            {
                var line = entry.Entry.Lines[i];
                lines[i] = line.Party is null ? line.Description : JournalLineText.Display(line.Description, NameOrNull(catalog, new LineExplainContext(entry, i, audit, events), onFailure));
            }

            texts[j] = lines;
        }

        return texts;
    }

    /// <summary>The line's party name, or null when an explainer fails (reported to <paramref name="onFailure"/>).</summary>
    private static string? NameOrNull(ModuleCatalog catalog, LineExplainContext context, Action<Exception>? onFailure)
    {
        try
        {
            return Of(catalog, context);
        }
        catch (InvalidOperationException e)
        {
            onFailure?.Invoke(e);
            return null;
        }
    }
}

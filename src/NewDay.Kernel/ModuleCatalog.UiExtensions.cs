namespace NewDay.Kernel;

/// <summary>
/// UI extensions on generated records and views (#553, spec <c>docs/specs/ui-extensions.md</c>): merges
/// module-registered and partner-manifest <see cref="RecordExtension"/>s and <see cref="ViewExtension"/>s
/// deterministically during <see cref="ModuleCatalog.Build"/>.
/// </summary>
public sealed partial class ModuleCatalog
{
    private readonly List<(string Module, string Entity, RecordExtension Extension)> _recordUiExtensions = [];
    private readonly List<(string Module, ViewExtension Extension)> _viewUiExtensions = [];

    private void ApplyRecordUiExtensions()
    {
        foreach (var (module, entity, ext) in _recordUiExtensions)
        {
            var index = _recordReads.FindIndex(r => r.Entity == entity);
            if (index < 0)
            {
                _notices.Add($"Module '{module}' extends record '{entity}', which no installed module registers; the extension is skipped.");
                continue;
            }

            var record = _recordReads[index];
            var seenRelatedIds = record.Related.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
            var validRelated = new List<RelatedList>();
            foreach (var list in ext.Related ?? [])
            {
                if (list is null || string.IsNullOrWhiteSpace(list.Id))
                {
                    _problems.Add($"Module '{module}' adds an invalid related list to record '{entity}'.");
                    continue;
                }

                if (!seenRelatedIds.Add(list.Id))
                {
                    _problems.Add($"Module '{module}' adds duplicate related list '{list.Id}' to record '{entity}'.");
                    continue;
                }

                validRelated.Add(list);
            }

            var seenActionCmds = record.Actions.Select(r => r.Command).ToHashSet(StringComparer.Ordinal);
            var validActions = new List<RecordAction>();
            foreach (var action in ext.Actions ?? [])
            {
                if (action is null || string.IsNullOrWhiteSpace(action.Command))
                {
                    _problems.Add($"Module '{module}' adds an invalid action to record '{entity}'.");
                    continue;
                }

                if (!seenActionCmds.Add(action.Command))
                {
                    _problems.Add($"Module '{module}' adds duplicate action '{action.Command}' to record '{entity}'.");
                    continue;
                }

                validActions.Add(action);
            }

            var seenSectionIds = record.Sections.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
            var seenSectionFields = record.Sections.SelectMany(s => s.Fields).ToHashSet(StringComparer.Ordinal);
            var validSections = new List<RecordSection>();
            foreach (var section in ext.Sections ?? [])
            {
                if (section is null || string.IsNullOrWhiteSpace(section.Id))
                {
                    _problems.Add($"Module '{module}' adds a record section without an id to '{entity}'.");
                    continue;
                }

                if (section.Labels is null || !section.Labels.TryGetValue("en", out var en) || string.IsNullOrWhiteSpace(en))
                {
                    _problems.Add($"Module '{module}' adds record section '{section.Id}' to '{entity}' without a non-blank 'en' label.");
                }

                if (section.Fields is null || section.Fields.Count == 0 || section.Fields.Any(string.IsNullOrWhiteSpace))
                {
                    _problems.Add($"Module '{module}' adds record section '{section.Id}' to '{entity}' without any fields.");
                }
                else
                {
                    foreach (var f in section.Fields)
                    {
                        if (!seenSectionFields.Add(f))
                        {
                            _problems.Add($"Module '{module}' places field '{f}' in multiple sections on record '{entity}'.");
                        }
                    }
                }

                if (!seenSectionIds.Add(section.Id))
                {
                    _problems.Add($"Module '{module}' adds duplicate record section '{section.Id}' to '{entity}'.");
                    continue;
                }

                validSections.Add(section);
            }

            var protectedFields = new HashSet<string>(StringComparer.Ordinal);
            if (!string.IsNullOrWhiteSpace(record.TitleField))
            {
                protectedFields.Add(record.TitleField);
            }

            if (!string.IsNullOrWhiteSpace(record.NumberField))
            {
                protectedFields.Add(record.NumberField);
            }

            if (!string.IsNullOrWhiteSpace(record.StatusField))
            {
                protectedFields.Add(record.StatusField);
            }

            foreach (var hidden in ext.HiddenFields ?? [])
            {
                if (protectedFields.Contains(hidden))
                {
                    _problems.Add($"Module '{module}' cannot hide header field '{hidden}' on record '{entity}'.");
                }
            }

            var mergedOrder = (ext.FieldOrder?.Count ?? 0) == 0
                ? record.FieldOrder
                : [.. record.FieldOrder.Concat(ext.FieldOrder!).Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.Ordinal)];
            var mergedHidden = (ext.HiddenFields?.Count ?? 0) == 0
                ? record.HiddenFields
                : [.. record.HiddenFields.Concat(ext.HiddenFields!).Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.Ordinal)];

            _recordReads[index] = record with
            {
                Related = [.. record.Related, .. validRelated],
                Actions = [.. record.Actions, .. validActions],
                Sections = [.. record.Sections, .. validSections],
                FieldOrder = mergedOrder,
                HiddenFields = mergedHidden,
            };
        }
    }

    private void ApplyViewExtensions()
    {
        foreach (var group in _viewUiExtensions.GroupBy(e => e.Extension.ViewId, StringComparer.Ordinal))
        {
            var index = _views.FindIndex(v => ViewId(v) == group.Key);
            if (index < 0)
            {
                foreach (var entry in group)
                {
                    _notices.Add($"Module '{entry.Module}' extends view '{group.Key}', which no installed module registers; the extension is skipped.");
                }

                continue;
            }

            var current = _views[index];
            foreach (var entry in group)
            {
                var (updated, problems) = ViewExtensionApplier.Apply(current, [entry.Extension], entry.Module);
                current = updated;
                _problems.AddRange(problems);
            }

            _views[index] = current;
        }
    }
}

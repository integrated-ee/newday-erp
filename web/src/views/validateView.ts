import type { ContractCatalog, FieldMeta } from '../contracts/types';
import { WIDGET_CATALOG, isWidgetCompatible, isWidgetType } from './catalog';
import { applyFieldHints } from './fieldHints';
import { appPagePath, DRAFT_MEMBERS, type ViewDefinition, type ViewIssue, type ViewIssueCode } from './viewDefinition';

type Json = Record<string, unknown>;

const isObject = (value: unknown): value is Json => typeof value === 'object' && value !== null && !Array.isArray(value);
const isNonEmptyString = (value: unknown): value is string => typeof value === 'string' && value.trim() !== '';
const isWholeNumber = (value: unknown): value is number => typeof value === 'number' && Number.isInteger(value);
const visible = (field: FieldMeta) => field.type !== 'id' && !field.hints?.hidden;

/**
 * Checks a view definition (untrusted data, e.g. authored by an agent) against the widget catalog
 * and the contract catalog. Returns every issue found; an empty array means the view may render.
 * See the issue codes in `ViewIssueCode`. `views` are the other views served with it: a grid's
 * `create.view` must name a form view among them (#221).
 */
export function validateView(view: unknown, catalog: ContractCatalog, views: readonly unknown[] = []): ViewIssue[] {
  const issues: ViewIssue[] = [];
  const add = (code: ViewIssueCode, path: string, message: string) => issues.push({ code, path, message });

  if (!isObject(view)) {
    add('view.invalid-shape', '', 'A view definition must be an object.');
    return issues;
  }

  const label = (value: unknown, path: string, required: boolean) => {
    if (value === undefined && !required) return;
    if (!isObject(value)) {
      if (required) add('view.invalid-shape', path, `${path} must be a text in Estonian and English.`);
      else add('view.missing-label', path, `${path} must have both "et" and "en".`);
      return;
    }
    for (const lang of ['et', 'en'] as const) {
      if (!isNonEmptyString(value[lang])) add('view.missing-label', `${path}.${lang}`, `${path} has no ${lang === 'et' ? 'Estonian' : 'English'} text.`);
    }
  };

  if (!isNonEmptyString(view.id)) add('view.invalid-shape', 'id', 'The view needs an id.');
  if (typeof view.version !== 'number' || !Number.isInteger(view.version) || view.version < 1) {
    add('view.invalid-shape', 'version', 'The version must be a positive whole number.');
  }
  const kind = view.kind;
  if (kind !== 'form' && kind !== 'grid' && kind !== 'page') add('view.invalid-shape', 'kind', 'The kind must be "form", "grid" or "page".');
  // Grid and page views are navigation entries (spec reports-and-navigation-ui RN63, RN64).
  const inNavigation = kind === 'grid' || kind === 'page';
  label(view.title, 'title', true);
  if (view.preview !== undefined && view.preview !== 'journal-lines' && view.preview !== 'totals') {
    add('view.invalid-shape', 'preview', 'The preview must be "journal-lines" or "totals".');
  } else if (view.preview === 'totals' && kind !== 'form') {
    add('view.invalid-shape', 'preview', 'Only a form view has a totals preview.');
  }
  if (view.totals !== undefined) {
    if (kind !== 'form') add('view.invalid-shape', 'totals', 'Only a form view has preview totals.');
    if (!Array.isArray(view.totals)) {
      add('view.invalid-shape', 'totals', 'Totals must be a list.');
    } else {
      view.totals.forEach((total, i) => {
        const path = `totals[${i}]`;
        if (!isObject(total)) {
          add('view.invalid-shape', path, `${path} must be an object.`);
          return;
        }
        if (!isNonEmptyString(total.event)) add('view.invalid-shape', `${path}.event`, 'A total needs the event it is read from.');
        if (!isNonEmptyString(total.field)) add('view.invalid-shape', `${path}.field`, 'A total needs the event member it shows.');
        label(total.label, `${path}.label`, true);
      });
    }
  }

  // Lists of the simulation panel (previewLists): only on a form view; each names its event, member, label and columns.
  if (view.previewLists !== undefined) {
    if (kind !== 'form') add('view.invalid-shape', 'previewLists', 'Only a form view has preview lists.');
    if (!Array.isArray(view.previewLists)) {
      add('view.invalid-shape', 'previewLists', 'previewLists must be a list.');
    } else {
      view.previewLists.forEach((list, i) => {
        const path = `previewLists[${i}]`;
        if (!isObject(list)) {
          add('view.invalid-shape', path, `${path} must be an object.`);
          return;
        }
        if (!isNonEmptyString(list.event)) add('view.invalid-shape', `${path}.event`, 'A preview list needs the event it is read from.');
        if (!isNonEmptyString(list.field)) add('view.invalid-shape', `${path}.field`, 'A preview list needs the event member it shows.');
        label(list.label, `${path}.label`, true);
        if (!Array.isArray(list.columns) || list.columns.length === 0) {
          add('view.invalid-shape', `${path}.columns`, 'A preview list needs at least one column.');
        } else {
          list.columns.forEach((column, j) => {
            const at = `${path}.columns[${j}]`;
            if (!isObject(column) || !isNonEmptyString(column.field)) add('view.invalid-shape', at, `${at} needs the row member it shows.`);
            else label(column.label, `${at}.label`, true);
          });
        }
      });
    }
  }

  // Source documents on a form (spec file-upload FU17): only a boolean, only on a form view.
  if (view.attachments !== undefined) {
    if (typeof view.attachments !== 'boolean') add('view.invalid-shape', 'attachments', 'attachments must be true or false.');
    else if (kind !== 'form') add('view.invalid-shape', 'attachments', 'Only a form view takes source documents.');
  }

  /** Checks one placement (form field or grid column) against the available fields. */
  const placement = (entry: unknown, path: string, fields: Map<string, FieldMeta>, seen: Set<string>) => {
    if (!isObject(entry)) {
      add('view.invalid-shape', path, `${path} must be an object.`);
      return;
    }
    const name = entry.field;
    const field = typeof name === 'string' ? fields.get(name) : undefined;
    if (!field) {
      add('view.unknown-field', `${path}.field`, `"${String(name)}" is not a field that can be shown here.`);
    } else if (seen.has(field.name)) {
      add('view.duplicate-field', `${path}.field`, `"${field.name}" is placed more than once.`);
    } else {
      seen.add(field.name);
    }
    if (entry.widget !== undefined) {
      if (!isWidgetType(entry.widget)) {
        add('view.unknown-widget', `${path}.widget`, `"${String(entry.widget)}" is not in the widget catalog.`);
      } else if (field && (WIDGET_CATALOG[entry.widget].accepts.length === 0 || !isWidgetCompatible(entry.widget, field))) {
        add('view.incompatible-widget', `${path}.widget`, `The ${entry.widget} widget cannot show a ${field.type} field.`);
      } else if (!field && WIDGET_CATALOG[entry.widget].accepts.length === 0) {
        add('view.incompatible-widget', `${path}.widget`, `The ${entry.widget} widget cannot show a field.`);
      }
    }
    label(entry.label, `${path}.label`, false);
  };

  if (kind === 'form') {
    if (view.columns !== undefined) add('view.invalid-shape', 'columns', 'A form view has sections, not columns.');
    if (!isNonEmptyString(view.command)) {
      add('view.invalid-shape', 'command', 'A form view needs the command it submits.');
    }
    const base = isNonEmptyString(view.command) ? catalog.commands.find((c) => c.name === view.command) : undefined;
    if (isNonEmptyString(view.command) && !base) add('view.unknown-command', 'command', `There is no command "${view.command}".`);

    if (view.fieldHints !== undefined) {
      if (!isObject(view.fieldHints)) {
        add('view.invalid-shape', 'fieldHints', 'Field hints must be an object keyed by field path.');
      } else if (base) {
        for (const [path, hint] of Object.entries(view.fieldHints)) {
          const at = `fieldHints.${path}`;
          const m = /^([^.[\]]+)(?:\[\]\.([^.[\]]+))?$/.exec(path);
          const parent = m ? base.fields.find((f) => f.name === m[1]) : undefined;
          const field = m?.[2] ? (parent?.type === 'lines' ? parent.fields?.find((f) => f.name === m[2]) : undefined) : parent;
          if (!field) {
            add('view.unknown-field', at, `"${path}" is not a field of ${base.name}.`);
            continue;
          }
          if (
            !isObject(hint) ||
            (hint.lookup === undefined && hint.currencyField === undefined && hint.defaultFrom === undefined && hint.lookupFilter === undefined && hint.debitCredit === undefined)
          ) {
            add('view.invalid-shape', at, 'A field hint needs a lookup, a currencyField, a defaultFrom, a lookupFilter or debitCredit.');
            continue;
          }
          if (hint.debitCredit !== undefined) {
            // Spec general-journal-ui GJU31: a decimal or money cell of a lines grid, entered as Debit and Credit.
            if (hint.debitCredit !== true) add('view.invalid-shape', `${at}.debitCredit`, 'debitCredit must be true.');
            else if (!m?.[2]) add('view.invalid-shape', `${at}.debitCredit`, `Only a cell of a lines grid can be entered as Debit and Credit; "${path}" is not one.`);
            else if (field.type !== 'decimal' && field.type !== 'money') {
              add('view.invalid-shape', `${at}.debitCredit`, `Only an amount can be entered as Debit and Credit, not a ${field.type} field.`);
            }
          }
          if (hint.defaultFrom !== undefined) {
            const from = hint.defaultFrom as unknown;
            if (!isObject(from) || !isNonEmptyString(from['event']) || !isNonEmptyString(from['field'])) {
              add('view.invalid-shape', `${at}.defaultFrom`, 'A defaultFrom names the simulated event and its field.');
            }
          }
          if (hint.lookup !== undefined) {
            if (!isNonEmptyString(hint.lookup)) add('view.invalid-shape', `${at}.lookup`, 'The lookup must name an entity.');
            // An integer may be picked too: a line-number picker (production-web.md mechanism 6, PW116).
            else if (field.type !== 'text' && field.type !== 'reference' && field.type !== 'integer') add('view.incompatible-widget', `${at}.lookup`, `A lookup cannot pick a ${field.type} field.`);
          }
          if (hint.currencyField !== undefined) {
            const currency = isNonEmptyString(hint.currencyField) ? base.fields.find((f) => f.name === hint.currencyField) : undefined;
            if (field.type === 'money') {
              // Spec ui-hints UH27: the contract makes it money already ([Money] on the record). Repeating its own currency
              // field keeps an older or stored view usable; anything else contradicts the contract.
              if (!field.currencyField || hint.currencyField !== field.currencyField) {
                add('view.invalid-shape', `${at}.currencyField`, field.currencyField ? `The contract says the currency is in "${field.currencyField}".` : 'The contract says this amount is in the base currency.');
              }
            } else if (field.type !== 'decimal') add('view.invalid-shape', `${at}.currencyField`, `Only a decimal field can be money, not a ${field.type} field.`);
            else if (!currency || currency.type !== 'text') add('view.invalid-shape', `${at}.currencyField`, 'The currency must be a top-level text field.');
          }
          if (hint.lookupFilter !== undefined) {
            // Spec ui-polish U39: a picker's filters, each "$field" (a top-level field of the command) or a literal.
            const filterAt = `${at}.lookupFilter`;
            const hasLookup = field.type === 'reference' || field.reference !== undefined || (isNonEmptyString(hint.lookup) && (field.type === 'text' || field.type === 'integer'));
            if (!isObject(hint.lookupFilter)) {
              add('view.invalid-shape', filterAt, 'A lookupFilter must be an object of filter name to "$field" or a literal text.');
            } else if (!hasLookup) {
              add('view.invalid-shape', filterAt, `Only a field with a lookup can filter it; "${path}" has none.`);
            } else {
              // The filters the lookup takes, when the metadata lists them: a misspelt name (partyID) would be refused.
              const entity = isNonEmptyString(hint.lookup) ? hint.lookup : field.reference?.entity;
              const declared = catalog.lookups ? (catalog.lookups.find((l) => l.entity === entity)?.filters ?? []) : undefined;
              for (const [name, source] of Object.entries(hint.lookupFilter)) {
                if (declared && !declared.includes(name)) {
                  add(
                    'view.unknown-filter',
                    `${filterAt}.${name}`,
                    `"${name}" is not a filter of lookup "${entity ?? path}"; its filters: ${declared.length > 0 ? declared.join(', ') : 'none'}.`,
                  );
                  continue;
                }
                if (typeof source !== 'string' || source.trim() === '') {
                  add('view.invalid-shape', `${filterAt}.${name}`, 'A filter value must be "$field" or a literal text.');
                  continue;
                }
                if (!source.startsWith('$')) continue;
                const from = base.fields.find((f) => f.name === source.slice(1));
                if (!from || !visible(from) || from.type === 'lines') {
                  add('view.unknown-field', `${filterAt}.${name}`, `"${source.slice(1)}" is not a top-level field of ${base.name}.`);
                }
              }
            }
          }
        }
      }
    }
    if (view.queryPreview !== undefined) {
      // A query read alongside the form (production-web.md mechanism 5): a query of the catalog, its declared filters,
      // each "$field" (a top-level field of the command) or a literal, and a title in both languages.
      const preview = view.queryPreview;
      if (!isObject(preview) || !isNonEmptyString(preview.query) || !isObject(preview.filters)) {
        add('view.invalid-shape', 'queryPreview', 'A queryPreview names a query, its filters and a title.');
      } else {
        const query = catalog.queries?.find((q) => q.name === preview.query);
        if (!query) add('view.unknown-query', 'queryPreview.query', `There is no query "${preview.query}".`);
        for (const [name, source] of Object.entries(preview.filters)) {
          const at = `queryPreview.filters.${name}`;
          if (query && !(query.filters ?? []).includes(name) && !(query.ranges ?? []).some((r) => name === `${r}From` || name === `${r}To`)) {
            add('view.unknown-filter', at, `"${name}" is not a filter of query "${query.name}".`);
            continue;
          }
          if (typeof source !== 'string' || source.trim() === '') {
            add('view.invalid-shape', at, 'A filter value must be "$field" or a literal text.');
            continue;
          }
          if (!source.startsWith('$') || !base) continue;
          const from = base.fields.find((f) => f.name === source.slice(1));
          if (!from || !visible(from) || from.type === 'lines') add('view.unknown-field', at, `"${source.slice(1)}" is not a top-level field of ${base.name}.`);
        }
        label(preview.title, 'queryPreview.title', true);
      }
    }
    if (view.defaults !== undefined) {
      if (!isObject(view.defaults)) {
        add('view.invalid-shape', 'defaults', 'Defaults must be an object keyed by field name.');
      } else {
        for (const [name, value] of Object.entries(view.defaults)) {
          const at = `defaults.${name}`;
          if (typeof value !== 'string') {
            add('view.invalid-shape', at, 'A default must be "$today" or a literal text.');
            continue;
          }
          const field = base?.fields.find((f) => f.name === name);
          if (base && (!field || !visible(field) || field.type === 'lines')) add('view.unknown-field', at, `"${name}" is not a top-level field of ${base.name}.`);
        }
      }
    }
    // Placements are checked against the command as the view shows it (a text field made a lookup may use the lookup widget).
    const command = base ? applyFieldHints(base, view as unknown as ViewDefinition) : undefined;

    if (view.sections !== undefined) {
      if (!Array.isArray(view.sections)) {
        add('view.invalid-shape', 'sections', 'Sections must be a list.');
      } else {
        const fields = new Map((command?.fields ?? []).filter(visible).map((f) => [f.name, f]));
        const seen = new Set<string>();
        const sectionIds = new Set<string>();
        view.sections.forEach((section, i) => {
          const path = `sections[${i}]`;
          if (!isObject(section)) {
            add('view.invalid-shape', path, `${path} must be an object.`);
            return;
          }
          if (!isNonEmptyString(section.id)) add('view.invalid-shape', `${path}.id`, 'Every section needs an id.');
          else if (sectionIds.has(section.id)) add('view.invalid-shape', `${path}.id`, `Section id "${section.id}" is used twice.`);
          else sectionIds.add(section.id);
          if (section.columns !== undefined && section.columns !== 1 && section.columns !== 2 && section.columns !== 3) {
            add('view.invalid-shape', `${path}.columns`, 'Columns must be 1, 2 or 3.');
          }
          label(section.title, `${path}.title`, false);
          if (!Array.isArray(section.fields)) {
            add('view.invalid-shape', `${path}.fields`, 'Fields must be a list.');
            return;
          }
          if (!command) return; // field checks need the command
          section.fields.forEach((entry, j) => placement(entry, `${path}.fields[${j}]`, fields, seen));
        });
        if (command) {
          // Not a company's custom field: a view made for every company cannot place it, and the form shows a required one
          // at once anyway, under "Other fields" (layoutAlgorithm; docs/specs/invoice-logo-and-address.md decision 13).
          for (const field of command.fields.filter((f) => visible(f) && f.required && !f.custom)) {
            if (!seen.has(field.name)) {
              add('view.missing-required-field', 'sections', `Required field "${field.name}" is not on the form.`);
            }
          }
        }
      }
    }
  }

  // A form's draft command (docs/specs/sales-invoice-drafts.md, Web, DR80): the name of a command which, like the form's
  // own command, has the members draftId and draftVersion. The rule is the members, not the name.
  if (view.draft !== undefined) {
    if (kind !== 'form' || !isNonEmptyString(view.draft)) {
      add('view.invalid-shape', 'draft', 'Only a form view names a draft command, by its name.');
    } else {
      const draft = catalog.commands.find((c) => c.name === view.draft);
      const base = isNonEmptyString(view.command) ? catalog.commands.find((c) => c.name === view.command) : undefined;
      if (!draft) {
        add('view.unknown-command', 'draft', `There is no command "${view.draft}".`);
      } else {
        const lacking = [draft, ...(base ? [base] : [])].flatMap((c) => DRAFT_MEMBERS.filter((m) => !c.fields.some((f) => f.name === m)).map((m) => `${c.name}.${m}`));
        if (lacking.length > 0) add('view.unknown-field', 'draft', `A form and its draft command both need ${DRAFT_MEMBERS.join(' and ')}; missing: ${lacking.join(', ')}.`);
      }
    }
  }

  // Spec ui-polish U48: a grid or page view may name its navigation section and the scope that shows it; spec
  // reports-and-navigation-ui RN63: the section's order and the entry's navOrder are whole numbers.
  if (view.section !== undefined) {
    const section = view.section;
    if (!inNavigation) {
      add('view.invalid-shape', 'section', 'Only a grid or page view is in the navigation, so only those have a section.');
    } else if (!isObject(section)) {
      add('view.invalid-shape', 'section', 'A section must be an object: { "id": "...", "title": { "et": "...", "en": "..." }, "order": 10 }.');
    } else {
      if (!isNonEmptyString(section.id)) add('view.invalid-shape', 'section.id', 'A section needs an id.');
      const title = section.title;
      if (!isObject(title) || !isNonEmptyString(title.en) || !isNonEmptyString(title.et)) {
        add('view.invalid-shape', 'section.title', 'A section title must be a text in Estonian and English.');
      }
      if (section.order !== undefined && !isWholeNumber(section.order)) add('view.invalid-shape', 'section.order', 'A section order must be a whole number.');
    }
  }
  if (view.navOrder !== undefined) {
    if (!inNavigation) add('view.invalid-shape', 'navOrder', 'Only a grid or page view is in the navigation, so only those have a navOrder.');
    else if (!isWholeNumber(view.navOrder)) add('view.invalid-shape', 'navOrder', 'navOrder must be a whole number.');
  }
  if (view.scope !== undefined) {
    if (!inNavigation) add('view.invalid-shape', 'scope', 'Only a grid or page view is in the navigation, so only those have a scope.');
    else if (!isNonEmptyString(view.scope)) add('view.invalid-shape', 'scope', 'A scope must be a non-empty text.');
  }

  // Spec reports-and-navigation-ui RN63: a page view names a page of the web app and nothing a form or grid has.
  if (kind === 'page') {
    if (!isNonEmptyString(view.page)) add('view.invalid-shape', 'page', 'A page view needs the page it opens.');
    else if (appPagePath(view.page) === undefined) add('view.unknown-page', 'page', `There is no page "${view.page}".`);
    for (const member of ['query', 'command', 'columns', 'sections'] as const) {
      if (view[member] !== undefined) add('view.invalid-shape', member, `A page view has no ${member}.`);
    }
  } else if (view.page !== undefined) {
    add('view.invalid-shape', 'page', 'Only a page view opens a page.');
  }

  if (view.create !== undefined) {
    const create = view.create;
    if (kind !== 'grid') {
      add('view.invalid-shape', 'create', 'Only a grid view names the form that creates its rows.');
    } else if ((create as unknown) === false) {
      // No New on this list, whatever its entity's commands (spec operations-web "create: false", OW7, OW8).
    } else if (!isObject(create)) {
      add('view.invalid-shape', 'create', 'create must be false or an object: { "view": "<form view id>" }.');
    } else if (!isNonEmptyString(create.view)) {
      add('view.invalid-shape', 'create.view', 'create.view must name a form view.');
    } else {
      const target = views.find((v) => isObject(v) && v.id === create.view);
      if (!isObject(target)) add('view.unknown-view', 'create.view', `There is no view "${create.view}".`);
      else if (target.kind !== 'form') add('view.not-a-form', 'create.view', `The view "${create.view}" is not a form, so it cannot create rows.`);
    }
  }

  if (view.listActions !== undefined) {
    if (kind !== 'grid') {
      add('view.invalid-shape', 'listActions', 'Only a grid view offers list actions.');
    } else if (!Array.isArray(view.listActions)) {
      add('view.invalid-shape', 'listActions', 'listActions must be a list.');
    } else {
      view.listActions.forEach((action, i) => {
        const path = `listActions[${i}]`;
        if (!isObject(action)) {
          add('view.invalid-shape', path, `${path} must be an object.`);
          return;
        }
        if (!isNonEmptyString(action.command)) add('view.invalid-shape', `${path}.command`, 'A list action needs the command it opens.');
        else if (!catalog.commands.some((c) => c.name === action.command)) add('view.unknown-command', `${path}.command`, `There is no command "${action.command}".`);
        label(action.label, `${path}.label`, true);
        if (!isObject(action.prefill)) add('view.invalid-shape', `${path}.prefill`, 'A list action needs its prefill: an object keyed by field.');
      });
    }
  }

  if (kind === 'grid') {
    if (view.sections !== undefined) add('view.invalid-shape', 'sections', 'A grid view has columns, not sections.');
    if (!isNonEmptyString(view.query)) add('view.invalid-shape', 'query', 'A grid view needs the query whose rows it shows.');
    const query = isNonEmptyString(view.query) ? catalog.queries.find((q) => q.name === view.query) : undefined;
    if (isNonEmptyString(view.query) && !query) add('view.unknown-query', 'query', `There is no query "${view.query}".`);

    if (view.columns !== undefined) {
      if (!Array.isArray(view.columns)) {
        add('view.invalid-shape', 'columns', 'Columns must be a list.');
      } else if (query) {
        const fields = new Map(query.columns.filter(visible).map((f) => [f.name, f]));
        const seen = new Set<string>();
        view.columns.forEach((entry, i) => placement(entry, `columns[${i}]`, fields, seen));
      }
    }
  }

  // Spec list-usability LU61: the filters above a list, each an equality filter of the query on a column with options
  // or a yes/no column (a select; list-usability-2 LV57) or a range of the query (two dates).
  if (view.filters !== undefined) {
    const filters = view.filters;
    if (kind !== 'grid' || !Array.isArray(filters) || !filters.every((f) => isObject(f) && isNonEmptyString(f.field))) {
      add('view.invalid-shape', 'filters', 'Only a grid view has filters: a list of { "field": "..." }.');
    } else {
      const query = isNonEmptyString(view.query) ? catalog.queries.find((q) => q.name === view.query) : undefined;
      if (query) {
        const seen = new Set<string>();
        filters.forEach((entry, i) => {
          const at = `filters[${i}].field`;
          const field = (entry as Json).field as string;
          if (seen.has(field)) {
            add('view.duplicate-field', at, `"${field}" is a filter more than once.`);
            return;
          }
          seen.add(field);
          if ((query.ranges ?? []).includes(field)) return;
          if ((query.filters ?? []).includes(field)) {
            const column = query.columns.find((c) => c.name === field);
            // A filter shows as a select (options), a yes/no select, a single date (list-usability-2 §6, #544),
            // or a picker over the lookup the query names for it (spec filter-pickers FP42).
            const picker = typeof query.filterLookups?.[field] === 'string' && query.filterLookups[field] !== '';
            if (!column?.options?.length && column?.type !== 'boolean' && column?.type !== 'date' && !picker) add('view.invalid-shape', at, `"${field}" has no values to choose from, so it cannot be shown as a filter.`);
            return;
          }
          const takes = [...(query.filters ?? []), ...(query.ranges ?? [])];
          add('view.unknown-filter', at, `"${field}" is not a filter or range of query "${query.name}"; it takes: ${takes.length > 0 ? takes.join(', ') : 'none'}.`);
        });
      }
    }
  }

  // Spec list-usability-2 LV84 (erratum PE15): a grid of a query with required filters names each of them in `filters`,
  // so a person can always fill them in; one issue per missing filter, in the query's filterRequired order.
  if (kind === 'grid' && isNonEmptyString(view.query)) {
    const query = catalog.queries.find((q) => q.name === view.query);
    const shown = Array.isArray(view.filters) ? view.filters.filter(isObject).map((f) => (f as Json).field) : [];
    for (const missing of (query?.filterRequired ?? []).filter((f) => !shown.includes(f))) {
      add('view.invalid-shape', 'filters', `The query needs the filter "${missing}", so the view must show it in its filters.`);
    }
  }

  return issues;
}

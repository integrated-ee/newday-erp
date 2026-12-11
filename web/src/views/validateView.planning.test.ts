import { planningCatalog, requirementsView } from '../test/planningFixtures';
import { validateView, type ViewDefinition, type ViewIssue } from './viewDefinition';

// docs/specs/list-usability-2.md LV84 (#492): a view of a query with required filters must name each of them in
// `filters`, so a person can always fill them in: `view.invalid-shape` at `filters`, naming the missing one (args
// `missing`; ViewIssue carries no args today, so the issue's message must name it). One issue per missing filter, in
// the query's filterRequired order (the coordinator's ruling on #492 question 6).

const codes = (issues: ViewIssue[]) => issues.map((i) => `${i.code} @ ${i.path}`);

describe('validateView: required filters (LV84)', () => {
  it('the shipped view naming itemNo and locationCode is valid', () => {
    expect(codes(validateView(requirementsView, planningCatalog()))).toEqual([]);
  });

  it('a view that leaves out locationCode is view.invalid-shape at filters, naming locationCode', () => {
    const view: ViewDefinition = { ...requirementsView, filters: [{ field: 'itemNo' }] };

    const issues = validateView(view, planningCatalog());

    expect(codes(issues)).toEqual(['view.invalid-shape @ filters']);
    const issue = issues[0] as ViewIssue & { args?: Record<string, string> };
    expect(issue.args?.['missing'] ?? issue.message).toContain('locationCode');
  });

  it('a view without filters at all has one issue per missing required filter, in the query\'s order (ruling on #492 question 6)', () => {
    const { filters: _, ...bare } = requirementsView;

    const issues = validateView(bare as ViewDefinition, planningCatalog()) as (ViewIssue & { args?: Record<string, string> })[];

    expect(codes(issues)).toEqual(['view.invalid-shape @ filters', 'view.invalid-shape @ filters']);
    const named = issues.map((i) => i.args?.['missing'] ?? i.message);
    expect(named[0]).toContain('itemNo');
    expect(named[0]).not.toContain('locationCode');
    expect(named[1]).toContain('locationCode');
    expect(named[1]).not.toContain('itemNo');
  });

  it('the multi-value item picker is a valid view filter (it has a lookup, FP42)', () => {
    const view: ViewDefinition = { ...requirementsView, filters: [{ field: 'locationCode' }, { field: 'itemNo' }] };
    expect(codes(validateView(view, planningCatalog()))).toEqual([]);
  });

  it('LV85 (#544): a single-date equality filter (asOf) is valid on a grid view', () => {
    const view: ViewDefinition = { ...requirementsView, filters: [{ field: 'itemNo' }, { field: 'locationCode' }, { field: 'asOf' }] };
    expect(codes(validateView(view, planningCatalog()))).toEqual([]);
  });
});

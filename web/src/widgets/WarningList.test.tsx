import { screen, waitFor } from '@testing-library/react';
import { ServerTextContext } from '../i18n/serverText';
import { renderIn } from '../test/render';
import { duplicateNextStep, flat, realMessages, vatDuplicate, vatDuplicateText } from '../test/warningFixtures';
import { WarningList } from './WarningList';

// docs/specs/command-warnings.md section 9 (#324): the shared WarningList — a heading (Warnings / Hoiatused), per
// warning the tag Warning / Hoiatus (not colour alone), the localized text and the next step on the next line, class
// "notice notice-warning" inside a role="status" region that is mounted empty and filled after mount, never taking the
// focus. Assumed props (the spec names none): `warnings` (TypedError[]).

describe('WarningList', () => {
  it.each([
    ['en', 'Warnings', 'Warning', vatDuplicateText.en('C-0001'), duplicateNextStep.en],
    ['et', 'Hoiatused', 'Hoiatus', vatDuplicateText.et('C-0001'), duplicateNextStep.et],
  ] as const)('%s: heading, tag, text and next step in a live region', async (locale, heading, tag, text, next) => {
    const before = document.activeElement;
    const { container } = renderIn(
      <ServerTextContext.Provider value={realMessages}>
        <WarningList warnings={[vatDuplicate('C-0001')]} />
      </ServerTextContext.Provider>,
      locale,
    );

    const region = await screen.findByRole('status');
    await waitFor(() => expect(flat(region)).toContain(text));
    expect(flat(region)).toContain(heading);
    expect(screen.getByText(tag)).toBeInTheDocument();
    expect(flat(region)).toContain(next);
    expect(flat(region).indexOf(text)).toBeLessThan(flat(region).indexOf(next));
    expect(region.querySelector('.notice.notice-warning') ?? (region.matches('.notice.notice-warning') ? region : null)).not.toBeNull();
    expect(document.activeElement).toBe(before);
    expect(container.querySelector('[role="alertdialog"], [role="dialog"]'), 'never a dialog').toBeNull();
  });

  it('renders nothing for no warnings', () => {
    const { container } = renderIn(<WarningList warnings={[]} />, 'en');

    expect(container.querySelector('.notice.notice-warning')).toBeNull();
    expect(screen.queryByText('Warnings')).not.toBeInTheDocument();
  });
});

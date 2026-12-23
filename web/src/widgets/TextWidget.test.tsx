import { act, render, screen } from '@testing-library/react';
import { TextWidget } from './TextWidget';

// jsdom has no layout and no ResizeObserver, so both are given here; e2e/line-cards.spec.ts turns a real page.

afterEach(() => {
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

function givenSize(width: number, textHeight: number) {
  vi.spyOn(HTMLElement.prototype, 'clientWidth', 'get').mockReturnValue(width);
  vi.spyOn(HTMLElement.prototype, 'scrollHeight', 'get').mockReturnValue(textHeight);
}

it('F43: a text that wraps is as high as its lines, also when it gets another width', () => {
  let resized = () => {};
  const disconnect = vi.fn();
  vi.stubGlobal(
    'ResizeObserver',
    class {
      constructor(changed: () => void) {
        resized = changed;
      }
      observe() {}
      disconnect = disconnect;
    },
  );
  givenSize(332, 30);
  const { unmount } = render(<TextWidget id="text" label="Description" wrap value="Consulting services for November 2026" onChange={() => {}} />);
  expect(screen.getByLabelText('Description').style.height).toBe('30px');

  givenSize(104, 84);
  act(() => resized());
  expect(screen.getByLabelText('Description').style.height).toBe('84px');

  unmount();
  expect(disconnect).toHaveBeenCalled();
});

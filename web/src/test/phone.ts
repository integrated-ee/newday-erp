import { act } from '@testing-library/react';

/**
 * jsdom knows no media queries: says whether the app has its phone layout (`usePhone`, #950), and turns the phone while the app
 * runs. `vi.unstubAllGlobals()` undoes it.
 */
export function givenPhone(phone = true) {
  const watching = new Set<() => void>();
  vi.stubGlobal('matchMedia', () => ({
    matches: phone,
    addEventListener: (_: string, changed: () => void) => watching.add(changed),
    removeEventListener: (_: string, changed: () => void) => watching.delete(changed),
  }));
  return {
    turn(to: boolean) {
      act(() => {
        phone = to;
        watching.forEach((changed) => changed());
      });
    },
  };
}

import { expect, test, type Page } from '@playwright/test';

// #931 against the mock API (npm run test:e2e): on the narrowest phones the top bar fits, also in a wide fallback font, as
// the Linux runner has. It was 323 px wide on a 320 px screen, so every page could be scrolled sideways, and the palette's button
// was squeezed to less than its icon.

const PAGES = ['/', '/setup/system', '/views/sales.invoice-list', '/views/sales.invoice'];

/** Every text in a wide font that is there on Windows, macOS and Linux (DejaVu Sans is as wide as Verdana). */
async function wideFont(page: Page) {
  await page.addStyleTag({ content: `* { font-family: Verdana, 'DejaVu Sans' !important; }` });
}

for (const width of [320, 360]) {
  for (const [locale, menu] of [
    ['en', 'Menu'],
    ['et', 'Menüü'],
  ] as const) {
    test(`#931 the top bar fits at ${width} px in a wide font (${locale})`, async ({ page }) => {
      await page.request.post('/api/__reset', { headers: { Authorization: 'Bearer dev:admin@dev' } });
      await page.addInitScript((l) => window.localStorage.setItem('newday.locale', l), locale);
      await page.goto('/');
      await page.getByRole('button', { name: /admin@dev/ }).click();
      await expect(page.locator('h1.page-title')).toBeVisible();
      await page.setViewportSize({ width, height: 740 });

      for (const path of PAGES) {
        await page.goto(path);
        await expect(page.locator('h1').first()).toBeVisible();
        await wideFont(page);

        const bar = page.locator('.topbar');
        const { inner, outer } = await bar.evaluate((e) => ({ inner: e.scrollWidth, outer: e.clientWidth }));
        expect(inner, `${path}: nothing in the bar sticks out`).toBeLessThanOrEqual(outer);
        for (const button of await bar.getByRole('button').all()) {
          const box = (await button.boundingBox())!;
          const what = `${path}: ${(await button.getAttribute('aria-label')) ?? (await button.textContent())}`;
          expect(box.x + box.width, `${what} ends inside the screen`).toBeLessThanOrEqual(width);
          expect(box.width, `${what} is wide enough to touch`).toBeGreaterThanOrEqual(24);
          expect(box.height, `${what} is high enough to touch`).toBeGreaterThanOrEqual(24);
        }
        // The Menu button keeps its name when it shows only its icon.
        await expect(bar.getByRole('button', { name: menu, exact: true })).toBeVisible();
      }
    });
  }
}

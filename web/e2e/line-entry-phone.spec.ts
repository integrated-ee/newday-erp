import { expect, test, type Page } from '@playwright/test';

// #901 against the mock API (npm run test:e2e): Enter in the last cell of the last line adds a line and puts the cursor in its
// description (spec form-usability F26), also when the key arrives just after the form was drawn for another reason. The
// cursor stayed in the old cell then: seen on a phone, and at any width when the machine is slow.

test.use({ timezoneId: 'Europe/Tallinn' });

async function openInvoice(page: Page) {
  await page.request.post('/api/__reset', { headers: { Authorization: 'Bearer dev:admin@dev' } });
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'en'));
  await page.goto('/');
  await page.getByRole('button', { name: /admin@dev/ }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Queue' })).toBeVisible();
  await page.goto('/views/sales.invoice');
  await page.getByRole('combobox', { name: 'Customer' }).fill('Põhja');
  await page.getByRole('option', { name: /Põhja Puit OÜ/ }).click();
}

for (const [name, width] of [
  ['phone', 390],
  ['desktop', 1280],
] as const) {
  test(`#901 Enter right after the form was drawn again still goes to the new line (${name})`, async ({ page }) => {
    await page.setViewportSize({ width, height: 844 });
    await openInvoice(page);
    await page.getByLabel('Description, line 1').fill('Consulting');
    await page.getByLabel('Quantity, line 1').fill('1');
    await page.getByLabel('Unit price, line 1').fill('100');
    await page.getByRole('combobox', { name: 'Product posting group, line 1' }).fill('SERV');
    await page.getByRole('option', { name: /SERVICES/ }).click();

    // On a slow machine there is a moment between drawing the form and running its effects. The key is sent in it: as soon as
    // the simulation of the complete line changes the Simulation panel (only that: what the pick itself draws, such as its
    // list closing, is too early and proves nothing).
    const cdp = await page.context().newCDPSession(page);
    await cdp.send('Emulation.setCPUThrottlingRate', { rate: 6 });
    const tax = page.getByRole('combobox', { name: 'Tax category, line 1' });
    await tax.fill('STAN');
    await expect(page.getByRole('option', { name: /STANDARD/ })).toBeVisible();
    await tax.evaluate((input) => {
      const panel = document.querySelector('aside.preview')!;
      new MutationObserver((_, observer) => {
        if ((input as HTMLInputElement).value !== 'STANDARD') return;
        observer.disconnect();
        document.documentElement.dataset.sent = 'yes';
        input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }));
      }).observe(panel, { subtree: true, childList: true, characterData: true });
    });
    await page.getByRole('option', { name: /STANDARD/ }).click();

    await expect(page.locator('html[data-sent]'), 'the key was sent').toHaveCount(1);
    await expect(page.getByLabel('Description, line 2')).toBeFocused();
  });
}

import { readFileSync } from 'node:fs';
import { expect, test, type Page } from '@playwright/test';

// #950 against the mock API (npm run test:e2e), spec docs/specs/form-usability.md section 7: on a phone each line of a form is
// a card. Which cells a card has in view is tested in FormRenderer.lineCards.test.tsx; here is what needs a browser: the layout,
// a picker's list, the keys and turning the phone. page-width.spec.ts opens every form at 320 px with a wide font (F45).

interface Command {
  name: string;
  schema: { properties: Record<string, { items?: { properties?: object } }> };
}
const { commands } = JSON.parse(readFileSync(new URL('../../contracts/ui-metadata.json', import.meta.url), 'utf8')) as { commands: Command[] };
const FORMS = commands.filter(({ schema }) => Object.values(schema.properties).some(({ items }) => items?.properties)).map(({ name }) => `/commands/${name}`);

async function signIn(page: Page, locale: 'en' | 'et' = 'en') {
  await page.request.post('/api/__reset', { headers: { Authorization: 'Bearer dev:admin@dev' } });
  await page.addInitScript((l) => window.localStorage.setItem('newday.locale', l), locale);
  page.on('dialog', (dialog) => void dialog.accept().catch(() => {})); // a form with a new line asks before it is left
  await page.goto('/');
  await page.getByRole('button', { name: /admin@dev/ }).click();
  await expect(page.locator('h1.page-title')).toBeVisible();
}

const card = (page: Page, n: number) => page.getByRole('group', { name: `Line ${n}`, exact: true });
const field = (page: Page, name: string, n = 1) => page.getByLabel(`${name}, Line ${n}`, { exact: true });
const boxOf = async (page: Page, name: string, n = 1) => (await field(page, name, n).boundingBox())!;

for (const locale of ['en', 'et'] as const) {
  test(`#950 F33: no form with lines scrolls sideways on a phone, nor do its lines (${locale})`, async ({ page }) => {
    test.setTimeout(240_000);
    await signIn(page, locale);
    const faults: string[] = [];
    let cards = 0;
    for (const form of FORMS) {
      await page.setViewportSize({ width: 375, height: 812 });
      await page.goto(form);
      await expect(page.locator('.lines-editor').first(), form).toBeAttached({ timeout: 20_000 });
      await page.evaluate(() => {
        document.querySelectorAll('main details:not([open])').forEach((more) => more.setAttribute('open', ''));
        for (const editor of document.querySelectorAll('.lines-editor')) if (!editor.querySelector('tr[data-index]')) editor.querySelector<HTMLElement>('.lines-actions button')!.click();
      });
      await expect(page.locator('.lines-editor:not(:has(tr[data-index]))'), form).toHaveCount(0);
      // Every cell in view, also those behind the buttons.
      await page.evaluate(() => document.querySelectorAll<HTMLElement>('.line-card-foot button[aria-expanded=false]').forEach((button) => button.click()));
      for (const width of [320, 375, 767]) {
        await page.setViewportSize({ width, height: 812 });
        const found = await page.evaluate(async () => {
          await new Promise((resolve) => requestAnimationFrame(() => requestAnimationFrame(resolve)));
          const wide = document.documentElement.clientWidth;
          const out = [...document.querySelectorAll<HTMLElement>('.lines-editor :is(input, textarea, select, button, label)')].filter((e) => {
            const { left, right, width: w } = e.getBoundingClientRect();
            return w > 0 && !e.closest('.visually-hidden') && (left < 0 || right > wide || e.closest('tr')!?.scrollWidth > e.closest('tr')!?.clientWidth);
          });
          return { over: document.documentElement.scrollWidth - wide, out: out.map((e) => e.getAttribute('aria-label') ?? e.textContent), cards: document.querySelectorAll('.line-cards tr[data-index]').length };
        });
        cards += found.cards;
        if (found.over > 0) faults.push(`${form} at ${width} px: the page is ${found.over} px too wide`);
        if (found.out.length > 0) faults.push(`${form} at ${width} px: outside the card: ${found.out.slice(0, 4).join('; ')}`);
      }
    }
    expect(cards).toBeGreaterThan(FORMS.length * 3 - 1);
    expect(faults, `${faults.length} faults:\n${faults.join('\n')}\n`).toEqual([]);
  });
}

test.describe('#950 on a 320 px screen', () => {
  test.use({ viewport: { width: 320, height: 740 } });

  test('F33: numbers share a row, each under its name; the others have the width of the card', async ({ page }) => {
    await signIn(page);
    await page.goto('/views/sales.invoice');
    const [description, quantity, price, group] = [await boxOf(page, 'Description'), await boxOf(page, 'Quantity'), await boxOf(page, 'Unit price'), await boxOf(page, 'Product posting group')];
    expect(Math.abs(quantity.y - price.y)).toBeLessThan(1);
    expect(price.x).toBeGreaterThan(quantity.x + quantity.width);
    expect(quantity.y).toBeGreaterThan(description.y + description.height);
    expect(group.y).toBeGreaterThan(quantity.y + quantity.height);
    expect(group.width).toBeGreaterThan(quantity.width + price.width);
    expect(Math.min(quantity.width, price.width)).toBeGreaterThan(100);
  });

  test('F52: the list of a picker is as wide as its field, under it, and shows a long name whole', async ({ page }) => {
    await signIn(page);
    const name = 'A posting group for services with a name that does not fit into one line of a phone';
    await page.route('**/api/lookup/**', (route) => route.fulfill({ json: [{ id: 'SERVICES', label: 'SERVICES', detail: name }] }));
    await page.goto('/views/sales.invoice');
    await field(page, 'Product posting group').press('ArrowDown');
    const option = page.getByRole('option', { name: /SERVICES/ });
    await expect(option).toContainText(name);
    const [picker, list] = [await boxOf(page, 'Product posting group'), (await page.getByRole('listbox').boundingBox())!];
    expect(Math.abs(list.x - picker.x)).toBeLessThan(1);
    expect(Math.abs(list.width - picker.width)).toBeLessThan(1);
    expect(list.y - (picker.y + picker.height)).toBeLessThan(5);
    expect(await option.evaluate((e) => e.scrollWidth - e.clientWidth)).toBe(0);
  });

  test('F40, F41: Tab goes past the trash button; a new card is on the screen with the cursor in it', async ({ page }) => {
    await signIn(page);
    await page.goto('/views/sales.invoice');
    await field(page, 'Tax category').focus();
    await page.keyboard.press('Tab');
    await expect(page.getByRole('button', { name: 'More line fields, Line 1' })).toBeFocused();
    await page.keyboard.press('Tab');
    await expect(page.getByRole('button', { name: 'Add line' })).toBeFocused();
    await page.keyboard.press('Enter');
    await expect(field(page, 'Description', 2)).toBeFocused();
    await expect(field(page, 'Description', 2)).toBeInViewport({ ratio: 1 });
    await expect(card(page, 2).getByRole('heading')).toBeInViewport();
  });
});

test('#950 F43: turning the phone gives the table and the cards again, and loses nothing', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await signIn(page);
  await page.goto('/views/sales.invoice');
  await field(page, 'Description').fill('Consulting');
  await field(page, 'Quantity').fill('12x');
  await field(page, 'Unit price').focus();
  const same = async () => {
    await expect(field(page, 'Description')).toHaveValue('Consulting');
    await expect(field(page, 'Quantity')).toHaveValue('12x');
    await expect(page.getByText('Enter a number.')).toBeVisible();
    await expect(field(page, 'Unit price')).toBeFocused();
  };
  await expect(card(page, 1)).toBeVisible();
  await same();
  await page.setViewportSize({ width: 844, height: 390 });
  await expect(page.getByRole('columnheader', { name: 'Quantity' })).toBeVisible();
  await expect(card(page, 1)).toHaveCount(0);
  await same();
  await page.setViewportSize({ width: 390, height: 844 });
  await expect(card(page, 1)).toBeVisible();
  await same();
});

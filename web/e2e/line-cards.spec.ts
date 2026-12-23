import { expect, test, type Page } from '@playwright/test';

// #950 against the mock API (npm run test:e2e), spec docs/specs/form-usability.md section 7: on a phone each line of a form is
// a card. Which cells a card has in view is tested in FormRenderer.lineCards.test.tsx; here is what needs a browser: the layout,
// a picker's list, the keys and turning the phone. wide-lines.spec.ts measures the cards of every form, with all their cells and
// in a wide font (F45).

async function open(page: Page, path: string, locale = 'en') {
  await page.request.post('/api/__reset', { headers: { Authorization: 'Bearer dev:admin@dev' } });
  await page.addInitScript((l) => window.localStorage.setItem('newday.locale', l), locale);
  await page.goto('/');
  await page.getByRole('button', { name: /admin@dev/ }).click();
  await expect(page.locator('h1.page-title')).toBeVisible();
  await page.goto(path);
}
const openInvoice = (page: Page) => open(page, '/views/sales.invoice');

const card = (page: Page, n: number) => page.getByRole('group', { name: `Line ${n}`, exact: true });
const field = (page: Page, name: string, n = 1) => page.getByLabel(`${name}, Line ${n}`, { exact: true });
const boxOf = async (page: Page, name: string, n = 1) => (await field(page, name, n).boundingBox())!;
const pick = async (page: Page, name: string, typed: string) => {
  await page.getByRole('combobox', { name, exact: true }).fill(typed);
  await page.getByRole('option').first().click();
};

test.describe('#950 on a 320 px screen', () => {
  test.use({ viewport: { width: 320, height: 740 } });

  test('F33: numbers share a row, each under its name; the others have the width of the card', async ({ page }) => {
    await openInvoice(page);
    const [description, quantity, price, group] = [await boxOf(page, 'Description'), await boxOf(page, 'Quantity'), await boxOf(page, 'Unit price'), await boxOf(page, 'Product posting group')];
    expect(Math.abs(quantity.y - price.y)).toBeLessThan(1);
    expect(price.x).toBeGreaterThan(quantity.x + quantity.width);
    expect(quantity.y).toBeGreaterThan(description.y + description.height);
    expect(group.y).toBeGreaterThan(quantity.y + quantity.height);
    expect(group.width).toBeGreaterThan(quantity.width + price.width);
    expect(Math.min(quantity.width, price.width)).toBeGreaterThan(100);
  });

  test('F52: the list of a picker is as wide as its field, under it, and shows a long name whole', async ({ page }) => {
    const name = 'A posting group for services with a name that does not fit into one line of a phone';
    await page.route('**/api/lookup/**', (route) => route.fulfill({ json: [{ id: 'SERVICES', label: 'SERVICES', detail: name }] }));
    await openInvoice(page);
    // The list has the name of its field too.
    const input = page.getByRole('combobox', { name: 'Product posting group, Line 1' });
    await input.press('ArrowDown');
    const option = page.getByRole('option', { name: /SERVICES/ });
    await expect(option).toContainText(name);
    const [picker, list] = [(await input.boundingBox())!, (await page.getByRole('listbox').boundingBox())!];
    expect(Math.abs(list.x - picker.x)).toBeLessThan(1);
    expect(Math.abs(list.width - picker.width)).toBeLessThan(1);
    expect(Math.abs(list.y - (picker.y + picker.height))).toBeLessThan(5);
    expect(await option.evaluate((e) => e.scrollWidth - e.clientWidth)).toBe(0);
    // The code on one line, and the name on the lines below it.
    const [code, long] = [option.locator('.lookup-option-label'), option.locator('.lookup-option-detail')];
    const [above, below] = [(await code.boundingBox())!, (await long.boundingBox())!];
    expect(above.height).toBeLessThan(1.5 * (await code.evaluate((e) => parseFloat(getComputedStyle(e).fontSize) * 1.5)));
    expect(below.y).toBeGreaterThan(above.y + above.height - 1);
    expect(below.height).toBeGreaterThan(above.height);
  });

  test('F40, F41: Tab goes past the trash button; a new card is on the screen with the cursor in it', async ({ page }) => {
    await openInvoice(page);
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

  test('F45: in Estonian and a wide font the rule of a price, the amount and a refusal with a long code stay in the card', async ({ page }) => {
    await open(page, '/commands/sales.create-order', 'et');
    await page.addStyleTag({ content: `* { font-family: Verdana, 'DejaVu Sans' !important; }` });
    await pick(page, 'Klient', 'C1');
    await pick(page, 'Ladu', 'MAIN');
    await page.getByLabel('Tellimuse kuupäev').fill('05.11.2026');
    await pick(page, 'Kauba nr, Rida 1', 'WIDGET');
    await page.getByLabel('Kogus, Rida 1').fill('8');
    await page.keyboard.press('Tab');
    const line = page.getByRole('group', { name: 'Rida 1', exact: true });
    await expect(line.getByText('Hinnareegel: Toy list price')).toBeVisible();
    /** The cells that reach out of the card, and the texts that reach out of their cell. */
    const out = () =>
      line.evaluate((card) => {
        const reaches = (part: DOMRect, place: DOMRect) => part.left < place.left - 1 || part.right > place.right + 1;
        return [...card.querySelectorAll('td')].flatMap((cell) => {
          const place = cell.getBoundingClientRect();
          const found = reaches(place, card.getBoundingClientRect()) ? [`the cell ${cell.className}`] : [];
          const texts = document.createTreeWalker(cell, NodeFilter.SHOW_TEXT);
          while (texts.nextNode()) {
            const range = document.createRange();
            range.selectNodeContents(texts.currentNode);
            const hidden = texts.currentNode.parentElement!.closest('.visually-hidden');
            if (!hidden && [...range.getClientRects()].some((part) => reaches(part, place))) found.push(texts.currentNode.textContent!);
          }
          return found;
        });
      });
    expect(await out()).toEqual([]);
    const refusal = { code: 'purchase.subcontract-unit-price-required', message: 'Give a unit price.', field: 'lines[0].unitPrice', rule: 'price', suggestion: null };
    await page.route('**/api/commands/sales.create-order', (route) =>
      route.fulfill({ status: 422, json: { status: 'refused', commandId: '6f1d2c3b-0000-4000-8000-000000000950', events: [], numbers: [], journalLines: [], warnings: [], errors: [refusal] } }),
    );
    await page.getByRole('button', { name: 'Loo müügitellimus' }).click();
    await expect(line.getByText(refusal.code)).toBeVisible();
    expect(await out()).toEqual([]);
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(320);
  });
});

test('#950 F43: a cell that only an open card shows is in the table too while the cursor is in it, with what is typed', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await openInvoice(page);
  await page.getByRole('button', { name: 'More line fields, Line 1' }).click();
  await field(page, 'Supply date').pressSequentially('2026-1');
  for (const size of [{ width: 844, height: 390 }, { width: 390, height: 844 }]) {
    await page.setViewportSize(size);
    await expect(card(page, 1)).toHaveCount(size.width < 768 ? 1 : 0);
    await expect(field(page, 'Supply date')).toBeFocused();
    await expect(field(page, 'Supply date')).toHaveValue('2026-1');
  }
});

test('#950 F43: turning the phone gives the table and the cards again, and loses nothing', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await openInvoice(page);
  const text = 'Consulting services for November 2026';
  await field(page, 'Description').fill(text);
  await field(page, 'Quantity').fill('12x');
  await field(page, 'Unit price').focus();
  /** How much of the text its field does not show; the two borders of the field do not count. */
  const cut = () => field(page, 'Description').evaluate((e) => Math.max(0, e.scrollHeight - e.clientHeight - 2));
  const same = async () => {
    await expect(field(page, 'Description')).toHaveValue(text);
    await expect.poll(cut).toBe(0);
    await expect(field(page, 'Quantity')).toHaveValue('12x');
    await expect(page.getByText('Enter a number.')).toBeVisible();
    await expect(field(page, 'Unit price')).toBeFocused();
  };
  await expect(card(page, 1)).toBeVisible();
  await same();
  const { height } = await boxOf(page, 'Description');
  await page.setViewportSize({ width: 844, height: 390 });
  await expect(page.getByRole('columnheader', { name: 'Quantity' })).toBeVisible();
  await expect(card(page, 1)).toHaveCount(0);
  await same();
  expect((await boxOf(page, 'Description')).height).toBeGreaterThan(height); // it wraps in its column
  await page.setViewportSize({ width: 390, height: 844 });
  await expect(card(page, 1)).toBeVisible();
  await same();
  await expect.poll(async () => (await boxOf(page, 'Description')).height).toBe(height);
});

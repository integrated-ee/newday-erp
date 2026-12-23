import { expect, test, type Page } from '@playwright/test';

// #950 against the mock API (npm run test:e2e), spec docs/specs/form-usability.md section 7: on a phone each line of a form is
// a card. Which cells a card has in view is tested in FormRenderer.lineCards.test.tsx; here is what needs a browser: the layout,
// a picker's list, the keys and turning the phone. wide-lines.spec.ts measures the cards of every form, and page-width.spec.ts
// opens every form at 320 px in a wide font (F45).

async function openInvoice(page: Page) {
  await page.request.post('/api/__reset', { headers: { Authorization: 'Bearer dev:admin@dev' } });
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'en'));
  await page.goto('/');
  await page.getByRole('button', { name: /admin@dev/ }).click();
  await expect(page.locator('h1.page-title')).toBeVisible();
  await page.goto('/views/sales.invoice');
}

const card = (page: Page, n: number) => page.getByRole('group', { name: `Line ${n}`, exact: true });
const field = (page: Page, name: string, n = 1) => page.getByLabel(`${name}, Line ${n}`, { exact: true });
const boxOf = async (page: Page, name: string, n = 1) => (await field(page, name, n).boundingBox())!;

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
    await field(page, 'Product posting group').press('ArrowDown');
    const option = page.getByRole('option', { name: /SERVICES/ });
    await expect(option).toContainText(name);
    const [picker, list] = [await boxOf(page, 'Product posting group'), (await page.getByRole('listbox').boundingBox())!];
    expect(Math.abs(list.x - picker.x)).toBeLessThan(1);
    expect(Math.abs(list.width - picker.width)).toBeLessThan(1);
    expect(Math.abs(list.y - (picker.y + picker.height))).toBeLessThan(5);
    expect(await option.evaluate((e) => e.scrollWidth - e.clientWidth)).toBe(0);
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
});

test('#950 F43: turning the phone gives the table and the cards again, and loses nothing', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await openInvoice(page);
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

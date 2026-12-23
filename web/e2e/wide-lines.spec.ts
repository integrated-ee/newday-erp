import { readFileSync } from 'node:fs';
import { expect, test, type Page } from '@playwright/test';

// #1072 against the mock API (npm run test:e2e), spec docs/specs/form-usability.md F46 to F50: no form is wider than its window
// because of its lines, the lines are never over the Simulation panel, which stays in one place, no input of a line is over
// another one, and a picker's list in a line is whole and at its picker. Every command with lines is opened, so a new one needs
// nothing here. How much room a table needs depends on the fonts of the machine: the tests say what holds with any, not which
// form has its panel beside it at which width. Below 768 px the lines are cards (F33, #950), and nothing stands out of its card.

const PHONES = [320, 767];
const WIDTHS = [...PHONES, 768, 1280, 1440, 1920];

interface Property {
  items?: { properties?: Record<string, unknown> };
}
interface Command {
  name: string;
  schema: { properties: Record<string, Property> };
}
const { commands } = JSON.parse(readFileSync(new URL('../../contracts/ui-metadata.json', import.meta.url), 'utf8')) as { commands: Command[] };
const FORMS = ['/views/sales.invoice', ...commands.filter(({ schema }) => Object.values(schema.properties).some(({ items }) => items?.properties)).map(({ name }) => `/commands/${name}`)];

/** The designed form of a credit memo takes the lines from its invoice and shows none. */
const WITHOUT_LINES = ['/commands/sales.post-credit-memo'];

/** How many tabs of the browser share the forms. */
const TABS = 4;

async function signIn(page: Page, locale: 'en' | 'et') {
  await page.addInitScript((l) => window.localStorage.setItem('newday.locale', l), locale);
  // On the smallest phone the wide font of page-width.spec.ts (F45).
  await page.addInitScript(() => {
    const style = document.createElement('style');
    style.media = '(max-width: 400px)';
    style.textContent = `* { font-family: Verdana, 'DejaVu Sans' !important; }`;
    document.addEventListener('DOMContentLoaded', () => document.head.append(style));
  });
  page.on('dialog', (dialog) => void dialog.accept().catch(() => {})); // a form with a new line asks before it is left
  await page.goto('/');
  await page.getByRole('button', { name: /admin@dev/ }).click();
  await expect(page.locator('h1.page-title')).toBeVisible();
}

/** Opens a form, with a line in each of its lists and the fields behind *More fields*; false when it shows no lines. */
async function open(page: Page, path: string) {
  await page.goto(path);
  await expect(page.locator('.form-main'), path).toBeVisible({ timeout: 20_000 });
  await page.evaluate(() => {
    document.querySelectorAll('main details:not([open])').forEach((more) => more.setAttribute('open', ''));
    for (const editor of document.querySelectorAll('.lines-editor')) if (!editor.querySelector('tr[data-index]')) editor.querySelector<HTMLElement>('.lines-actions button')!.click();
  });
  await expect(page.locator('.lines-editor:not(:has(tr[data-index]))'), path).toHaveCount(0);
  return (await page.locator('.lines-editor').count()) > 0;
}

/** Shows the cells behind *More line fields*, of the table or of each card; false when there are none. */
const showMoreCells = (page: Page) =>
  page.evaluate(() => {
    const more = document.querySelectorAll<HTMLElement>(':is(.lines-actions, .line-card-foot) button[aria-expanded=false]');
    more.forEach((button) => button.click());
    return more.length > 0;
  });

async function resize(page: Page, width: number) {
  await page.setViewportSize({ width, height: 900 });
  // The panel's place is measured after the form's.
  await page.evaluate(() => new Promise((resolve) => requestAnimationFrame(() => requestAnimationFrame(resolve))));
}

/** What is wrong with the form's lines at this width (F46 to F48), and how many of its tables scroll. */
const measure = (page: Page) =>
  page.evaluate(async () => {
    const faults: string[] = [];
    const place = (e: Element) => e.getBoundingClientRect();
    const main = document.querySelector('.form-main')!;
    const panel = document.querySelector('aside.preview');
    const isBeside = () => panel !== null && place(panel).left > place(main).left + 1;
    // The panel jumped between its two places without end where it was not known how wide the lines are.
    const places = new Set([isBeside()]);
    for (let frame = 0; frame < 10 && window.innerWidth > 1000; frame++) {
      await new Promise((resolve) => requestAnimationFrame(resolve));
      places.add(isBeside());
    }
    if (places.size > 1) faults.push('the Simulation panel jumps between its place beside the form and below it');
    const { scrollWidth, clientWidth } = document.documentElement;
    if (scrollWidth > clientWidth) faults.push(`the page is ${scrollWidth - clientWidth} px too wide`);
    const layout = document.querySelector('.form-layout')!;
    const form = place(main);
    const beside = isBeside();
    const panelLeft = beside ? place(panel!).left : 0;
    let scrolling = 0;
    for (const row of document.querySelectorAll('tr[data-index]')) {
      const inputs = [...row.querySelectorAll('input, textarea, select')].map(place);
      const over = inputs.filter((a, i) => inputs.some((b, j) => i < j && a.left < b.right - 1 && b.left < a.right - 1 && a.top < b.bottom - 1 && b.top < a.bottom - 1));
      if (over.length > 0) faults.push(`${over.length} inputs of a line lie over others`);
    }
    if ((clientWidth < 768) !== (document.querySelector('.lines-grid') === null)) faults.push('the lines are cards on a phone only');
    for (const card of document.querySelectorAll('.line-cards tr[data-index]')) {
      const { left: from, right: to } = place(card);
      const out = [...card.querySelectorAll('input, textarea, select, button, label')].map(place).filter(({ left, right, width }) => width > 0 && (left < from || right > to));
      if (out.length > 0) faults.push(`${out.length} controls or names stand out of their card`);
      const narrow = [...card.querySelectorAll('input:not([type=checkbox]), textarea, select')].map(place).filter(({ width }) => width > 0 && width < 72);
      if (narrow.length > 0) faults.push(`${narrow.length} fields of a card are narrower than 72 px`);
      const broken = [...card.querySelectorAll('.input-suffix')].filter((currency) => {
        const text = document.createRange();
        text.selectNodeContents(currency);
        return text.getClientRects().length > 1;
      });
      if (broken.length > 0) faults.push(`${broken.length} currencies of a card are broken over two lines`);
    }
    for (const editor of document.querySelectorAll('.lines-editor')) {
      const table = editor.querySelector('table')!;
      const box = table.parentElement!;
      const inBox = getComputedStyle(box).overflowX !== 'visible';
      const right = Math.max(...[...editor.children, ...(inBox ? [] : [table])].map((e) => place(e).right));
      if (right > form.right + 1) faults.push(`the lines end ${Math.round(right - form.right)} px right of the form's column`);
      if (beside && right > panelLeft) faults.push(`the lines are ${Math.round(right - panelLeft)} px over the Simulation panel`);
      if (!inBox || box.scrollWidth <= box.clientWidth) continue;
      scrolling++;
      if (box.scrollHeight > box.clientHeight + 1) faults.push('the lines scroll down in their box too');
      // The lines have all the room there is before they scroll.
      if (beside) faults.push('the lines scroll beside the Simulation panel');
      const page = layout.parentElement!;
      const free = place(page).right - parseFloat(getComputedStyle(page).paddingRight) - place(layout).right;
      if (free > 1) faults.push(`the lines scroll with ${Math.round(free)} px free on the right`);
    }
    return { faults, scrolling };
  });

for (const locale of ['en', 'et'] as const) {
  test(`#1072 no form with lines is wider than its window or lies over the Simulation panel (${locale})`, async ({ context }) => {
    test.setTimeout(300_000);
    const queue = [...FORMS];
    const faults: string[] = [];
    const withoutLines: string[] = [];
    let measured = 0;
    let scrolling = 0;
    const check = async (page: Page, what: string) => {
      for (const width of WIDTHS) {
        await resize(page, width);
        const found = await measure(page);
        measured++;
        scrolling += found.scrolling;
        faults.push(...found.faults.map((fault) => `${what} at ${width} px: ${fault}`));
      }
    };
    await Promise.all(
      Array.from({ length: TABS }, async () => {
        const page = await context.newPage();
        await signIn(page, locale);
        for (let path = queue.shift(); path !== undefined; path = queue.shift()) {
          try {
            if (!(await open(page, path))) {
              withoutLines.push(path);
              continue;
            }
            await check(page, path);
            const inTable = await showMoreCells(page);
            await resize(page, PHONES[0]!);
            const onCards = await showMoreCells(page);
            if (inTable || onCards) await check(page, `${path} with all its cells`);
          } catch (error) {
            // One form that does not open must not hide what the others have shown.
            faults.push(`${path}: ${String(error).split('\n')[0]}`);
          }
        }
      }),
    );

    expect(withoutLines).toEqual(WITHOUT_LINES);
    expect(FORMS.length).toBeGreaterThan(50);
    expect(measured).toBeGreaterThan(FORMS.length * WIDTHS.length);
    expect(scrolling, 'tables wider than the window').toBeGreaterThan(0);
    expect(faults.sort(), `${faults.length} faults:\n${faults.join('\n')}\n`).toEqual([]);
  });
}

/** What is wrong with the open list of the picker with the cursor (F49). */
const listFaults = (page: Page) =>
  page.evaluate(() => {
    const list = document.querySelector('.lookup-list');
    const field = document.activeElement!.getBoundingClientRect();
    if (!list) return ['no list is open'];
    const { left, right, top, bottom, width } = list.getBoundingClientRect();
    const wide = document.documentElement.clientWidth;
    const faults: string[] = [];
    if (left < 0 || right > wide) faults.push(`it is outside the window (${Math.round(left)}-${Math.round(right)})`);
    if (Math.abs(top - field.bottom) > 4) faults.push(`it is ${Math.round(top - field.bottom)} px below its picker`);
    // At the left edge of its picker, or as far left of it as it needs to end 8 px before the window does; never left of the lines.
    const from = Math.max(field.left, document.activeElement!.closest('.table-scroll')!.getBoundingClientRect().left);
    const expected = Math.min(from, wide - 8 - width);
    if (Math.abs(left - expected) > 1 || right < field.right - 1) faults.push(`it starts at ${Math.round(left)} px, not at ${Math.round(expected)}, under its picker (${Math.round(field.left)}-${Math.round(field.right)})`);
    for (const [x, y] of [[left + 3, top + 6], [right - 3, top + 6], [left + width / 2, bottom - 6]] as const) {
      const seen = y < window.innerHeight ? document.elementFromPoint(x, y) : list;
      if (!seen || !list.contains(seen)) faults.push(`it is cut off or covered at ${Math.round(x)}, ${Math.round(y)}`);
    }
    return faults;
  });

for (const [command, scrolls] of [
  ['purchase.post-invoice', true],
  ['sales.create-order', true],
  ['stock.post-receipt', true],
  ['journal.create-recurring', false],
] as const) {
  test(`#1072 the list of a picker in a line is whole and at its picker (${command})`, async ({ page }) => {
    await signIn(page, 'en');
    await open(page, `/commands/${command}`);
    const pickers = page.locator('tr[data-index="0"] .lookup-input');
    const list = page.locator('.lookup-list');
    const faults: string[] = [];
    let lists = 0;
    let scrolled = 0;
    for (const width of [768, 1280, 1440]) {
      await resize(page, width);
      for (const picker of await pickers.all()) {
        const label = await picker.evaluate((input) => (input as HTMLInputElement).labels?.[0]?.textContent);
        await picker.focus();
        await picker.press('ArrowDown');
        await expect(list.locator('li').first()).toBeVisible();
        await expect(list.getByText('Searching…')).toHaveCount(0);
        faults.push(...(await listFaults(page)).map((fault) => `${label} at ${width} px: ${fault}`));
        // The list goes along with its picker when the lines or the page scroll.
        scrolled += await page.evaluate(async () => {
          const box = document.querySelector('.lines-grid')!.parentElement!;
          const before = box.scrollLeft;
          box.scrollLeft += 20;
          window.scrollBy(0, 10);
          await new Promise((resolve) => requestAnimationFrame(() => requestAnimationFrame(resolve)));
          return box.scrollLeft - before;
        });
        faults.push(...(await listFaults(page)).map((fault) => `${label} at ${width} px, scrolled: ${fault}`));
        await picker.press('Escape');
        await expect(list).toHaveCount(0);
        lists++;
      }
    }
    expect(lists).toBeGreaterThan(2);
    if (scrolls) expect(scrolled, 'the lines scrolled under an open list').toBeGreaterThan(0);
    expect(faults, `${faults.length} faults:\n${faults.join('\n')}\n`).toEqual([]);
  });
}

test('#1072 a date in a line is seen whole (F46)', async ({ page }) => {
  await signIn(page, 'en');
  await open(page, '/commands/purchase.create-order');
  await resize(page, 768);
  const date = page.locator('tr[data-index="0"] .input-date').first();
  await date.fill('2026-11-05');
  expect(await date.evaluate((input) => input.scrollWidth - input.clientWidth)).toBe(0);
});

test('#1072 printed, no box cuts the lines off (F50), and a phone prints the table (#950)', async ({ page }) => {
  await signIn(page, 'en');
  await open(page, '/commands/purchase.post-invoice');
  const overflow = () => page.locator('.lines-grid').evaluate((table) => getComputedStyle(table.parentElement!).overflowX);
  await resize(page, 1280);
  expect(await overflow()).toBe('auto');
  await page.emulateMedia({ media: 'print' });
  expect(await overflow()).toBe('visible');
  await page.emulateMedia({ media: 'screen' });
  await resize(page, 390);
  await expect(page.locator('.line-cards')).toBeVisible();
  await page.emulateMedia({ media: 'print' });
  await expect(page.locator('.line-cards')).toHaveCount(0);
  expect(await overflow()).toBe('visible');
});

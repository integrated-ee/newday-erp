// @ts-nocheck
// Throwaway, never merged (#116): opens the approval card on the real stack in its main states, in English and Estonian, at
// 1440 and 320 px, and prints what it says and how it is laid out. It fails at its end so that the job uploads the pictures.
import { randomUUID } from 'node:crypto';
import { mkdirSync } from 'node:fs';
import { crc32, deflateSync } from 'node:zlib';
import { test } from '@playwright/test';
import { callTool, DEMO_COMPANY, mcpToken, rest, servers, tallinnDate } from './support';

const OUT = 'test-results-real/look';
const lines: string[] = [];
const say = (text = '') => text.split('\n').forEach((line) => lines.push(`LOOK| ${line}`));
const flush = () => {
  console.log(lines.join('\n'));
  lines.length = 0;
};
const problems: string[] = [];

/** How the page is laid out: what is too wide, cut or on top of something else, and where the parts of the card stand. */
const measure = () => {
  const width = document.documentElement.clientWidth;
  const short = (e: Element) => (e.textContent ?? '').replace(/\s+/g, ' ').trim().slice(0, 50);
  const boxed = (e: Element) => e.closest('.grid-scroll, .table-scroll') !== null;
  const seen = (e: Element) => e.getClientRects().length > 0 && !e.closest('.visually-hidden');
  const wrong: string[] = [];
  const over = document.documentElement.scrollWidth - width;
  if (over > 0) wrong.push(`the page is wider than the window by ${over}`);
  const inside = [...document.querySelectorAll('.approval-card *, .home-queue *')].filter(seen);
  for (const e of inside) {
    const r = e.getBoundingClientRect();
    if (!boxed(e) && (r.right > width + 1 || r.left < -1)) wrong.push(`outside the window: ${e.tagName} "${short(e)}" ${Math.round(r.left)}-${Math.round(r.right)}`);
    if (e.matches('button, a.button') && e.scrollWidth > e.clientWidth + 1) wrong.push(`cut text: "${short(e)}"`);
  }
  // Two texts on top of each other: the boxes of the lines of every text node.
  const texts: { of: Element; r: DOMRect }[] = [];
  for (const root of document.querySelectorAll('.approval-card, .home-queue')) {
    const walk = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
    for (let node = walk.nextNode(); node; node = walk.nextNode()) {
      if (!node.nodeValue!.trim() || !seen(node.parentElement!)) continue;
      const range = document.createRange();
      range.selectNodeContents(node);
      for (const r of range.getClientRects()) texts.push({ of: node.parentElement!, r });
    }
  }
  for (let i = 0; i < texts.length; i++)
    for (let j = i + 1; j < texts.length; j++) {
      const [a, b] = [texts[i]!, texts[j]!];
      const [x, y] = [Math.min(a.r.right, b.r.right) - Math.max(a.r.left, b.r.left), Math.min(a.r.bottom, b.r.bottom) - Math.max(a.r.top, b.r.top)];
      if (x > 2 && y > 6) wrong.push(`on top of each other: "${short(a.of)}" and "${short(b.of)}"`);
    }
  const parts = [...document.querySelectorAll('.approval-card :is(h1, h2, h3, .notice, .tag, .card-words, .grid-scroll, button, .button-row a, fieldset, textarea, .effect-details), .home-queue :is(.notice, .grid-scroll)')]
    .filter(seen)
    .map((e) => {
      const r = e.getBoundingClientRect();
      const table = e.matches('.grid-scroll') ? ` table ${Math.round(e.querySelector('table')!.getBoundingClientRect().width)}` : '';
      return `${e.tagName.toLowerCase()}${e.className ? `.${String(e.className).split(' ').join('.')}` : ''} x${Math.round(r.left)} y${Math.round(r.top + window.scrollY)} ${Math.round(r.width)}x${Math.round(r.height)}${table} "${short(e).slice(0, 34)}"${e instanceof HTMLButtonElement && e.disabled ? ' disabled' : ''}`;
    });
  return { wrong: [...new Set(wrong)], parts, text: (document.querySelector('main') as HTMLElement).innerText };
};

let number = 0;
/** Prints and photographs one state: the text once in each language, the layout at both widths. */
async function look(who, name: string, path: string, ready: (page) => Promise<unknown>, more?: (page) => Promise<unknown>) {
  const { page } = who;
  number++;
  try {
    for (const locale of ['en', 'et']) {
      await page.setViewportSize({ width: 1440, height: 900 });
      await page.evaluate((l) => window.localStorage.setItem('newday.locale', l), locale);
      await page.goto(path);
      await ready(page);
      await page.waitForTimeout(400);
      if (more) await more(page);
      for (const [width, height] of [[1440, 900], [320, 640]]) {
        await page.setViewportSize({ width, height });
        await page.waitForTimeout(200);
        const { wrong, parts, text } = await page.evaluate(measure);
        const title = `${String(number).padStart(2, '0')} ${name} ${locale} ${width}`;
        if (width === 1440) {
          say(`===== ${title}: text`);
          say(text);
        }
        say(`----- ${title}: ${wrong.length === 0 ? 'nothing too wide, cut or on top of something' : wrong.join(' | ')}`);
        if (locale === 'en') parts.forEach((part) => say(`      ${part}`));
        problems.push(...wrong.map((w) => `${title}: ${w}`));
        await page.screenshot({ path: `${OUT}/${title.replace(/ /g, '-')}.png`, fullPage: true });
      }
    }
  } catch (error) {
    problems.push(`${name}: ${String(error).slice(0, 700)}`);
    await page.screenshot({ path: `${OUT}/stopped-${number}.png`, fullPage: true }).catch(() => undefined);
  }
  await page.setViewportSize({ width: 1440, height: 900 }).catch(() => undefined);
  flush();
}

/** One thing after another; when one fails, the others are still looked at. */
async function part(name: string, action: () => Promise<unknown>) {
  try {
    await action();
  } catch (error) {
    problems.push(`${name}: ${String((error as Error).stack ?? error).slice(0, 900)}`);
  }
  flush();
}

const APPROVE = /^(Approve|Kinnita)$/;
const canApprove = (page) => page.waitForFunction(() => [...document.querySelectorAll('button')].some((b) => /^(Approve|Kinnita)$/.test(b.textContent ?? '') && !b.disabled), undefined, { timeout: 30_000 });
const isCard = (page) => page.locator('.approval-card').waitFor({ timeout: 30_000 });
const isRefused = (page) => page.locator('.approval-card [role=alert]').first().waitFor({ timeout: 30_000 });
const openDetails = (page) =>
  page.evaluate(() => document.querySelectorAll<HTMLButtonElement>('.effect-changes button[aria-expanded="false"]').forEach((b) => b.click()));

/** A small grey PNG, whole and valid. */
function png(): Buffer {
  const chunk = (type: string, data: Buffer) => {
    const body = Buffer.concat([Buffer.from(type, 'latin1'), data]);
    const [size, crc] = [Buffer.alloc(4), Buffer.alloc(4)];
    size.writeUInt32BE(data.length);
    crc.writeUInt32BE(crc32(body));
    return Buffer.concat([size, body, crc]);
  };
  const header = Buffer.alloc(13);
  header.writeUInt32BE(24, 0);
  header.writeUInt32BE(12, 4);
  header[8] = 8;
  const rows = Buffer.concat(Array.from({ length: 12 }, (_, y) => Buffer.concat([Buffer.from([0]), Buffer.alloc(24, 40 + y * 12)])));
  return Buffer.concat([Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]), chunk('IHDR', header), chunk('IDAT', deflateSync(rows)), chunk('IEND', Buffer.alloc(0))]);
}

test('looks at the approval card', async ({ browser, request }) => {
  test.setTimeout(1_200_000);
  mkdirSync(OUT, { recursive: true });
  const { server, web } = servers();

  async function person(name: string, microsoft = false) {
    const context = await browser.newContext({ baseURL: web, viewport: { width: 1440, height: 900 }, locale: 'en-GB', timezoneId: 'Europe/Tallinn' });
    await context.addInitScript(() => {
      if (!window.localStorage.getItem('newday.locale')) window.localStorage.setItem('newday.locale', 'en');
    });
    const page = await context.newPage();
    const who = { name, page, token: '' };
    page.on('request', (r) => {
      const sent = r.headers().authorization;
      if (sent && r.url().startsWith(`${web}/api/`)) who.token = sent.replace(/^Bearer /, '');
    });
    page.on('pageerror', (e) => problems.push(`${name} pageerror: ${e.message}`));
    page.on('console', (m) => {
      if (m.type() === 'error') problems.push(`${name} console: ${m.text().slice(0, 200)} ${m.location().url.replace(web, '')}`);
    });
    await page.goto('/');
    await page.getByRole('button', { name: 'Sign in', exact: true }).click();
    if (microsoft) await page.getByRole('link', { name: 'Sign in with Microsoft' }).click();
    await page.getByRole('button', { name: new RegExp(name) }).click();
    await page.locator('.home-queue').waitFor({ timeout: 60_000 });
    say(`${name} signed in`);
    return who;
  }
  const call = async (token: string, path: string, data?: unknown, company: string | null = DEMO_COMPANY) => {
    const headers = rest(token, company);
    const response = data === undefined ? await request.get(`${server}${path}`, { headers }) : await request.post(`${server}${path}`, { headers, data: JSON.stringify(data) });
    const text = await response.text();
    return { status: response.status(), body: text ? JSON.parse(text) : null };
  };
  const must = async (token: string, path: string, data?: unknown, company: string | null = DEMO_COMPANY) => {
    const { status, body } = await call(token, path, data, company);
    if (status >= 300) throw new Error(`${path}: ${status} ${JSON.stringify(body).slice(0, 900)}`);
    return body;
  };
  const WHY = { reason: 'Prepared for the look at the card' };
  const command = (who, name: string, data: object, company: string | null = DEMO_COMPANY) => must(who.token, `/commands/${name}`, { commandId: randomUUID(), provenance: WHY, ...data }, company);

  const admin = await person('admin@dev');
  await command(admin, 'identity.define-permission-set', { name: 'Reading', commands: ['reporting.read'] });
  await command(admin, 'identity.define-role', { name: 'Reader', permissionSets: ['Reading'] });
  await command(admin, 'identity.invite-person', { invitationId: randomUUID(), email: 'mari@example.test', displayName: 'Mari Kask', expiresOn: tallinnDate(5), roles: [{ role: 'Admin' }] });
  await command(admin, 'identity.invite-person', { invitationId: randomUUID(), email: 'peeter@example.test', displayName: 'Peeter Saar', expiresOn: tallinnDate(5), roles: [{ role: 'Reader' }] });
  const mari = await person('mari@example.test', true);
  const peeter = await person('peeter@example.test', true);
  const accountant = await person('accountant@dev');
  flush();

  const held = (code: string, actorKind: string, name: string) => ({ code, actorKind, command: name, level: 'approval-required' });
  const RULES = [
    held('agent-invoices', 'agent', 'sales.post-invoice'),
    held('customer-terms', 'person', 'customer.update'),
    held('logo', 'person', 'documents.set-company-logo'),
    held('fiscal-years', 'person', 'company.open-fiscal-year'),
    held('details', 'person', 'company.set-details'),
    held('callback-phones', 'person', 'vendor.set-callback-phone'),
  ];
  const rules = (list: object[]) => command(admin, 'policy.update', { rules: list });
  await rules(RULES);

  const agent = await mcpToken(browser, request);
  const customers = await must(admin.token, '/queries/customer.list');
  const customer = customers.find((c) => c.name === 'Põhja Puit OÜ') ?? customers[0];
  const invoiceLines = [
    { description: 'Consulting', quantity: 2.5, unitPrice: 80.4, productGroup: 'SERVICES', taxCategory: 'STANDARD' },
    { description: 'Travel', quantity: 1, unitPrice: 35, productGroup: 'SERVICES', taxCategory: 'STANDARD' },
  ];
  const ask = async () => {
    const answer = await callTool(request, agent, 'sales_post_invoice', {
      commandId: randomUUID(),
      customerId: customer.id,
      postingDate: tallinnDate(),
      lines: invoiceLines,
      provenance: {
        reason: 'Invoice the hours of consulting that the customer confirmed on 21 December',
        sources: [{ kind: 'customer', id: customer.id }, { kind: 'email', id: '<confirmation-20261221@mail.example>' }],
      },
    });
    return answer.policy.approvalId as string;
  };
  const card = (id: string) => `/approvals/${id}`;
  const press = async (who, name: RegExp) => who.page.getByRole('button', { name }).click();
  const english = (who) => who.page.evaluate(() => window.localStorage.setItem('newday.locale', 'en'));

  let first = '';
  let second = '';
  await part('a request of an agent', async () => {
    first = await ask();
    await look(admin, 'queue', '/#queue', (page) => page.locator(`a[href="/approvals/${first}"]`).waitFor({ timeout: 30_000 }));
    await look(admin, 'waiting, with the right', card(first), canApprove);
    await look(admin, 'waiting, details open', card(first), canApprove, openDetails);
    await look(peeter, 'waiting, without the right', card(first), isCard);
    await look(accountant, 'waiting, their own agent asked', card(first), isCard);
    await look(admin, 'the question of Reject', card(first), canApprove, async (page) => {
      await page.getByRole('button', { name: /^(Reject|Lükka tagasi)$/ }).click();
      await page.getByRole('button', { name: /^(Reject request|Lükka taotlus tagasi)$/ }).click();
    });
    await look(admin, 'Reject for another reason without a note', card(first), canApprove, async (page) => {
      await page.getByRole('button', { name: /^(Reject|Lükka tagasi)$/ }).click();
      await page.getByRole('radio').last().check();
      await page.getByRole('button', { name: /^(Reject request|Lükka taotlus tagasi)$/ }).click();
      await page.locator('.field-errors').waitFor();
    });
  });

  await part('approved in one press though the number moved', async () => {
    await english(admin);
    await admin.page.goto(card(first));
    await canApprove(admin.page);
    const shown = await admin.page.locator('.approval-card').innerText();
    // Another invoice takes the number that was shown.
    await command(admin, 'sales.post-invoice', { customerId: customer.id, postingDate: tallinnDate(), lines: invoiceLines.slice(1) });
    const answered = admin.page.waitForResponse((r) => r.request().method() === 'POST' && r.url().endsWith('/commands/approval.approve'));
    await press(admin, APPROVE);
    const result = await (await answered).json();
    say(`approved in one press: committed ${result.committed}; number shown ${/Sales invoice (\S+)/.exec(shown)?.[1]}, number given ${result.steps.flatMap((s) => s.numbers.map((x) => x.value)).join(', ')}`);
    await admin.page.locator('.home-queue .notice-success').waitFor();
    say(await admin.page.locator('.home-queue').innerText());
    const { wrong, parts } = await admin.page.evaluate(measure);
    say(`queue after the answer: ${wrong.join(' | ') || 'nothing too wide, cut or on top of something'}`);
    parts.forEach((p) => say(`      ${p}`));
    await admin.page.screenshot({ path: `${OUT}/queue-after-the-answer.png`, fullPage: true });
    await admin.page.locator('.home-queue .notice-success a').click();
    await admin.page.locator('main h1').waitFor();
    await admin.page.waitForTimeout(500);
    say(`Open leads to ${new URL(admin.page.url()).pathname}: ${await admin.page.locator('main h1').innerText()}`);
    await look(admin, 'answered: approved', card(first), isCard);
  });

  await part('what happens changed meanwhile', async () => {
    second = await ask();
    await english(mari);
    await mari.page.goto(card(second));
    await canApprove(mari.page);
    await rules(RULES.slice(0, 1));
    await command(admin, 'customer.update', { customerId: customer.id, paymentTermsDays: 45 });
    await rules(RULES);
    await press(mari, APPROVE);
    await mari.page.getByRole('table', { name: /What changed/ }).waitFor();
    const pressable = () => mari.page.getByRole('button', { name: APPROVE }).isEnabled();
    const atOnce = await pressable();
    await mari.page.waitForTimeout(1_300);
    say(`Approve can be pressed at once: ${atOnce}; a moment later: ${await pressable()}`);
    for (const width of [1440, 320]) {
      await mari.page.setViewportSize({ width, height: 900 });
      const { wrong, parts, text } = await mari.page.evaluate(measure);
      if (width === 1440) say(`===== changed meanwhile\n${text}`);
      say(`----- changed meanwhile ${width}: ${wrong.join(' | ') || 'nothing too wide, cut or on top of something'}`);
      parts.forEach((p) => say(`      ${p}`));
      await mari.page.screenshot({ path: `${OUT}/changed-meanwhile-${width}.png`, fullPage: true });
    }
    await mari.page.setViewportSize({ width: 1440, height: 900 });
  });

  await part('a request that approves another one', async () => {
    const wrapped = await must(admin.token, '/plans', {
      planId: randomUUID(),
      steps: [
        { command: 'approval.approve', input: { commandId: randomUUID(), approvalId: second } },
        { command: 'customer.update', input: { commandId: randomUUID(), customerId: customer.id, paymentTermsDays: 30, phone: null } },
      ],
      provenance: { reason: 'The invoice is right, and this customer gets 30 days from now on' },
    });
    const outer = wrapped.policy.approvalId;
    await look(mari, 'a request that approves another one', card(outer), canApprove);
    await look(accountant, 'the same, for whose agent asked for the inner one', card(outer), isRefused);
    await english(mari);
    await mari.page.goto(card(outer));
    await canApprove(mari.page);
    const answered = mari.page.waitForResponse((r) => r.request().method() === 'POST' && r.url().endsWith('/commands/approval.approve'));
    await press(mari, APPROVE);
    const both = await (await answered).json();
    say(`approved with the inner one: committed ${both.committed}: ${both.steps.map((s) => s.command).join(', ')}`);
    await mari.page.locator('.home-queue .notice-success').waitFor();
    say(await mari.page.locator('.home-queue').innerText());
    await look(mari, 'the inner one afterwards', card(second), isCard);
  });

  await part('what a request leaves empty', async () => {
    const details = await command(admin, 'company.set-details', { legalName: 'Demo OÜ' });
    await look(mari, 'company details with a name only', card(details.policy.approvalId), canApprove);
    const vendors = await must(admin.token, '/queries/vendor.list');
    const phone = await command(admin, 'vendor.set-callback-phone', { vendorId: vendors[0].id, phone: null });
    await look(mari, 'a callback phone left empty', card(phone.policy.approvalId), isCard);
    // Somebody else answers while the card is open.
    await english(admin);
    await admin.page.goto(card(details.policy.approvalId));
    await isCard(admin.page);
    await must(mari.token, '/commands/approval.approve', { commandId: randomUUID(), approvalId: details.policy.approvalId });
    await press(admin, /^Withdraw$/);
    await admin.page.getByRole('radio').first().check();
    await press(admin, /^Withdraw request$/);
    await admin.page.getByText(/has approved this request/).waitFor();
    say(`answered by another person meanwhile: ${await admin.page.locator('.approval-card').innerText()}`);
  });

  await part('commands that run along', async () => {
    let asked;
    for (const start of ['2027-01-01', '2028-01-01', '2029-01-01']) {
      const { body } = await call(admin.token, '/commands/company.open-fiscal-year', { commandId: randomUUID(), start, provenance: { reason: 'The next year has to be open before January' } });
      asked = body?.policy?.approvalId;
      if (asked) break;
      say(`open-fiscal-year ${start}: ${JSON.stringify(body).slice(0, 300)}`);
    }
    await look(mari, 'commands that run along', card(asked), canApprove);
  });

  await part('the logo', async () => {
    const response = await request.post(`${server}/documents/logo`, {
      headers: { Authorization: `Bearer ${admin.token}`, 'X-Company-Id': DEMO_COMPANY },
      multipart: { file: { name: 'logo.png', mimeType: 'image/png', buffer: png() }, reason: 'The new look from January' },
    });
    const body = await response.json();
    say(`logo: ${response.status()} ${JSON.stringify(body).slice(0, 300)}`);
    await look(mari, 'a command that is only approved', card(body.approvalId), canApprove);
    await english(mari);
    await mari.page.goto(card(body.approvalId));
    await canApprove(mari.page);
    await press(mari, /^Reject$/);
    await mari.page.getByRole('radio').first().check();
    await mari.page.getByRole('textbox').last().fill('The picture is too small.');
    await press(mari, /^Reject request$/);
    await mari.page.locator('.home-queue .notice-success').waitFor();
    say(await mari.page.locator('.home-queue .notice-success').innerText());
    await look(mari, 'answered: rejected', card(body.approvalId), isCard);
  });

  await part('an archived company', async () => {
    const old = randomUUID();
    await command(admin, 'company.create', { companyId: old, name: 'Vana Ladu OÜ', registrationNo: null, baseCurrency: 'EUR', country: 'EE', fiscalYearStart: '2026-01-01', baseCurrencyDecimals: 2, timeZone: 'Europe/Tallinn' }, null);
    await command(admin, 'policy.update', { rules: [held('zones', 'person', 'company.set-time-zone'), held('unarchive', 'person', 'company.unarchive')] }, old);
    const zone = await command(admin, 'company.set-time-zone', { timeZone: 'Europe/Helsinki' }, old);
    await command(admin, 'company.archive', {}, old);
    const back = await call(admin.token, '/commands/company.unarchive', { commandId: randomUUID(), provenance: { reason: 'The warehouse is used again' } }, old);
    say(`unarchive asked: ${back.status} ${JSON.stringify(back.body).slice(0, 400)}`);
    await mari.page.evaluate((id) => window.localStorage.setItem('newday.company', id), old);
    await look(mari, 'archived company, something else waits', card(zone.policy.approvalId), isCard);
    if (back.body?.policy?.approvalId) await look(mari, 'archived company, its unarchiving waits', card(back.body.policy.approvalId), isCard);
  });

  say('===== PROBLEMS');
  say(problems.length === 0 ? 'none' : problems.join('\n'));
  flush();
  throw new Error('Not a failure: the job uploads the pictures only when it fails.');
});

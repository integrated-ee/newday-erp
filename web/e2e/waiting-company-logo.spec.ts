import { expect, test, type Page } from '@playwright/test';

// docs/specs/invoice-logo-and-address.md CL45, CL46 (#920): the queue shows the picture of a logo change that waits for
// approval under its item's title, in its own proportions, at most 180 × 80 CSS pixels and never enlarged, and the page
// still fits a 320 px phone; a picture that cannot be shown says why in its row. The mock API has no such approval and no
// logo route, so the test answers them, and adds the upload to what the person may do, as company-logo.spec.ts does. A
// screenshot of each page is attached to the report.

const ADMIN = { Authorization: 'Bearer dev:admin@dev' };

/** A tall, a wide and a tiny picture, each a dark frame on white with a diagonal, so its proportions show. */
const PICTURES: Readonly<Record<string, readonly [number, number]>> = { 'ap-tall': [60, 400], 'ap-wide': [1200, 100], 'ap-tiny': [8, 8] };

const waitingLogo = (id: string, title: string, minutes: number, status = 'waiting') => ({
  id,
  title,
  command: 'documents.set-company-logo',
  actor: { kind: 'person', name: 'Mari Tamm' },
  createdAt: `2026-12-22T08:${String(minutes).padStart(2, '0')}:00Z`,
  status,
});

const QUEUE = [
  waitingLogo('ap-tall', 'Set company logo (tall)', 5),
  waitingLogo('ap-wide', 'Set company logo (wide)', 4),
  waitingLogo('ap-tiny', 'Set company logo (tiny)', 3),
  waitingLogo('ap-damaged', 'Set company logo (damaged)', 2),
  waitingLogo('ap-lost', 'Set company logo (no answer)', 1),
  waitingLogo('notice-1', 'Set company logo (notice)', 0, 'notice'),
];

const DAMAGED = JSON.stringify({
  errors: [{ code: 'company-logo.content-damaged', message: 'The stored bytes of the picture that waits for approval are missing or damaged.', field: null, rule: 'content-integrity' }],
});

/** The PNG bytes of a picture, drawn by the browser itself. */
async function png(page: Page, [width, height]: readonly [number, number]): Promise<Buffer> {
  const base64 = await page.evaluate(([w, h]) => {
    const canvas = document.createElement('canvas');
    canvas.width = w;
    canvas.height = h;
    const g = canvas.getContext('2d')!;
    g.fillStyle = '#ffffff';
    g.fillRect(0, 0, w, h);
    g.strokeStyle = '#1f3a5f';
    g.lineWidth = Math.max(1, Math.min(w, h) / 8);
    g.strokeRect(0, 0, w, h);
    g.beginPath();
    g.moveTo(0, 0);
    g.lineTo(w, h);
    g.stroke();
    return canvas.toDataURL('image/png').slice('data:image/png;base64,'.length);
  }, [width, height] as const);
  return Buffer.from(base64, 'base64');
}

const CASES = [
  { locale: 'en', home: 'Queue', alt: 'Company logo waiting for approval', damaged: 'The stored picture cannot be read.', lost: 'The picture could not be loaded.', notice: 'Notice' },
  { locale: 'et', home: 'Töölaud', alt: 'Kinnitamist ootav ettevõtte logo', damaged: 'Salvestatud pilti ei saa lugeda.', lost: 'Pilti ei õnnestunud laadida.', notice: 'Teade' },
] as const;

for (const { locale, home, alt, damaged, lost, notice } of CASES) {
  for (const width of [1440, 320]) {
    test(`CL45, CL46: the waiting logos in the queue, ${locale}, ${width} px`, async ({ page }) => {
      await page.request.post('/api/__reset', { headers: ADMIN });
      await page.addInitScript((language) => window.localStorage.setItem('newday.locale', language), locale);
      await page.goto('/');
      const bytes = new Map<string, Buffer>();
      for (const [id, size] of Object.entries(PICTURES)) bytes.set(id, await png(page, size));

      const asked: string[] = [];
      await page.route('**/api/documents/logo/approvals/*', (route) => {
        const id = decodeURIComponent(new URL(route.request().url()).pathname.split('/').pop() ?? '');
        asked.push(id);
        if (id === 'ap-lost') return route.abort('connectionreset');
        if (id === 'ap-damaged') return route.fulfill({ status: 500, contentType: 'application/json', body: DAMAGED });
        return route.fulfill({ status: 200, contentType: 'image/png', body: bytes.get(id) });
      });
      await page.route('**/api/me/commands', async (route) => {
        const response = await route.fetch();
        const body = (await response.json()) as { commands: string[] };
        await route.fulfill({ response, json: { ...body, commands: [...body.commands, 'documents.upload-logo'] } });
      });
      await page.route('**/api/queue', async (route) => {
        const response = await route.fetch();
        await route.fulfill({ response, json: [...QUEUE, ...((await response.json()) as object[])] });
      });

      await page.getByRole('button', { name: /admin@dev/ }).click();
      await expect(page.getByRole('heading', { level: 1, name: home })).toBeVisible();
      await page.setViewportSize({ width, height: 900 });

      const row = (title: string) => page.getByRole('row').filter({ hasText: title });
      const pictures = page.locator('#queue').getByRole('img', { name: alt });
      await expect(pictures).toHaveCount(3);
      for (const [id, size] of Object.entries(PICTURES)) {
        const picture = row(`(${id.slice(3)})`).getByRole('img', { name: alt });
        await expect(picture).toBeVisible();
        await expect.poll(() => picture.evaluate((img: HTMLImageElement) => img.complete && img.naturalWidth > 0)).toBe(true);
        const { w, h, nw, nh } = await picture.evaluate((img: HTMLImageElement) => {
          const box = img.getBoundingClientRect();
          return { w: box.width, h: box.height, nw: img.naturalWidth, nh: img.naturalHeight };
        });
        const what = `${id}, ${nw} × ${nh}, shown as ${w} × ${h}`;
        expect([nw, nh], what).toEqual([...size]);
        expect(w <= 180 && h <= 80, `${what}: at most 180 × 80`).toBe(true);
        expect(w <= nw && h <= nh, `${what}: never enlarged`).toBe(true);
        expect(Math.abs(w / h - nw / nh) / (nw / nh), `${what}: in its own proportions`).toBeLessThan(0.02);
      }
      await expect(row('(damaged)')).toContainText(damaged);
      await expect(row('(no answer)')).toContainText(lost);
      await expect(row('(notice)').getByRole('img')).toHaveCount(0);
      // A notice says what it is, not Snoozed (T31 of the approval card spec).
      await expect(row('(notice)').getByRole('cell').last()).toHaveText(notice);
      // The notice is never asked for (the dev server's StrictMode asks each waiting one twice).
      expect([...new Set(asked)].sort()).toEqual(['ap-damaged', 'ap-lost', 'ap-tall', 'ap-tiny', 'ap-wide']);

      // The queue itself, not the document: with a wide font the app's top bar alone is wider than 320 px, on every page.
      const queue = await page.locator('#queue').evaluate((e) => ({ inner: e.scrollWidth, outer: e.clientWidth, right: e.getBoundingClientRect().right }));
      expect(queue.inner).toBeLessThanOrEqual(queue.outer);
      expect(queue.right).toBeLessThanOrEqual(width);

      const shot = test.info().outputPath(`queue-${locale}-${width}.png`);
      await page.locator('#queue').scrollIntoViewIfNeeded();
      await page.screenshot({ path: shot, fullPage: true });
      await test.info().attach(`queue ${locale} ${width} px`, { path: shot, contentType: 'image/png' });
    });
  }
}

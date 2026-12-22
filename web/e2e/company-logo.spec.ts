import { expect, test } from '@playwright/test';

// docs/specs/invoice-logo-and-address.md CL36 (#503): on a phone the page fits with all four buttons. The mock API has no logo
// route, so the test answers it, and adds the upload to what the person may do.

const PNG = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=', 'base64');

for (const width of [320, 360]) {
  test(`CL36: Save, Cancel, Replace and Remove fit at ${width} px`, async ({ page }) => {
    await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'en'));
    await page.route('**/api/documents/logo', (route) => route.fulfill({ status: 200, contentType: 'image/png', body: PNG }));
    await page.route('**/api/me/commands', async (route) => {
      const response = await route.fetch();
      const body = (await response.json()) as { commands: string[] };
      await route.fulfill({ response, json: { ...body, commands: [...body.commands, 'documents.upload-logo', 'documents.clear-company-logo'] } });
    });
    await page.goto('/');
    await page.getByRole('button', { name: /admin@dev/ }).click();
    await expect(page.getByRole('heading', { level: 1, name: 'Queue' })).toBeVisible();
    await page.setViewportSize({ width, height: 740 });
    await page.goto('/setup/company-logo');
    await page.locator('input[type="file"]').setInputFiles({ name: 'logo.png', mimeType: 'image/png', buffer: PNG });

    for (const name of ['Save', 'Cancel', 'Replace', 'Remove']) {
      const box = await page.getByRole('button', { name, exact: true }).boundingBox();
      expect(box, name).not.toBeNull();
      expect(box!.x, name).toBeGreaterThanOrEqual(0);
      expect(box!.x + box!.width, name).toBeLessThanOrEqual(width);
    }
    // The page itself, not the document: with a wide font the app's top bar alone is wider than 320 px, on every page.
    const content = await page.locator('.company-logo').evaluate((e) => ({ inner: e.scrollWidth, outer: e.clientWidth, right: e.getBoundingClientRect().right }));
    expect(content.inner).toBeLessThanOrEqual(content.outer);
    expect(content.right).toBeLessThanOrEqual(width);
  });
}

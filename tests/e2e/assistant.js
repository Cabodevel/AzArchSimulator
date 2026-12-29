// Crea un diseño desde el documento de ejemplo con un modelo real y aplica la propuesta. Consume tu cuota de Claude.
async (page) => {
  await page.goto('http://localhost:5166/');
  await page.getByRole('tab', { name: 'Asistente' }).click({ timeout: 40000 });
  await page.locator('#prov').selectOption('claude');
  await page.locator('#doc').setInputFiles('docs/ejemplos/portal-pedidos.md');
  await page.getByRole('button', { name: 'Crear desde el documento' }).click();
  await page.locator('.proposal').waitFor({ timeout: 120000 });
  await page.waitForTimeout(600);
  await page.screenshot({ path: '.playwright-mcp/propuesta.png' });
  const before = await page.locator('.verdict-chip').innerText();
  await page.getByRole('button', { name: 'Aplicar propuesta' }).click(); await page.waitForTimeout(500);
  await page.getByRole('tab', { name: 'Validación' }).click(); await page.waitForTimeout(400);
  await page.screenshot({ path: '.playwright-mcp/aplicada.png' });
  const after = await page.locator('.verdict').innerText();
  const gaps = await page.locator('.gap-title').allInnerTexts();
  await page.locator('.bar').getByRole('button', { name: 'Deshacer', exact: true }).click(); await page.waitForTimeout(300);
  return { before, after, gaps: gaps.slice(0, 12), total: gaps.length, trasDeshacer: await page.locator('[data-id]').count() };
}

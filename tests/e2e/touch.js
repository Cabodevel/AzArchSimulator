// Gestos con los dedos, a 800 x 1280. Necesita una página táctil (hasTouch), en la web o en la app de Android.
async (page) => {
  const log = [], ok = (name, cond, extra = '') => log.push(`${cond ? 'OK  ' : 'FALLA'} ${name} ${cond ? '' : extra}`);
  page.setDefaultTimeout(8000);
  const settle = (ms = 300) => page.waitForTimeout(ms);
  const cdp = await page.context().newCDPSession(page);
  const send = (type, points) => cdp.send('Input.dispatchTouchEvent', { type, touchPoints: points.map(([x, y], id) => ({ x, y, id })) });
  const slide = async (from, to, steps = 6) => { for (let i = 1; i <= steps; i++) await send('touchMove', from.map((p, k) => [p[0] + (to[k][0] - p[0]) * i / steps, p[1] + (to[k][1] - p[1]) * i / steps])); };
  const box = id => page.locator(`[data-id="${id}"]`).first().boundingBox();
  // Sin contar los tiradores, que solo salen al seleccionarlo.
  const mid = async id => { const b = await box(id); return [b.x + b.width / 2, b.y + b.height / 2]; };
  const bar = t => page.locator('.bar').getByRole('button', { name: t, exact: true });
  const scale = () => page.evaluate(() => +document.querySelector('svg.canvas > g').getAttribute('transform').match(/scale\(([\d.]+)/)[1]);

  await page.locator('.canvas').waitFor({ timeout: 40000 }); await settle(1000);
  const later = page.getByRole('button', { name: 'Decidir más tarde' }); if (await later.isVisible()) await later.click();
  await page.evaluate(() => { window.confirm = () => true; });
  // Los paneles tapan el lienzo.
  for (const [panel, button] of [['.palette', 'Mostrar u ocultar servicios'], ['.side', 'Mostrar u ocultar el panel lateral']])
    if (await page.locator(panel).isVisible()) { await page.getByRole('button', { name: button }).click(); await settle(); }
  await bar('Nueva').click(); await settle();
  await page.locator('.template', { hasText: 'Web zonal' }).click(); await settle(600);
  const id = await page.evaluate(() => [...document.querySelectorAll('.node[data-id]')].map(e => e.dataset.id).find(i => i.startsWith('app')));
  const c = await page.locator('.canvas').boundingBox(), cx = c.x + c.width / 2, cy = c.y + c.height / 2;

  // Ampliar
  const z0 = await scale();
  await send('touchStart', [[cx - 60, cy]]); await send('touchStart', [[cx - 60, cy], [cx + 60, cy]]);
  await slide([[cx - 60, cy], [cx + 60, cy]], [[cx - 120, cy], [cx + 120, cy]]); await send('touchEnd', []); await settle();
  ok('dos dedos amplían', Math.abs(await scale() / z0 - 2) < .1, `${z0} -> ${await scale()}`);
  await page.getByRole('button', { name: 'Ajustar', exact: true }).click(); await settle();

  // Un arrastre interrumpido por otro dedo
  const b0 = await box(id), m0 = await mid(id), p = [b0.x + b0.width / 2, b0.y + b0.height / 3], undo = await bar('Deshacer').isDisabled();
  await send('touchStart', [p]); await slide([p], [[p[0] + 90, p[1] + 70]]); await settle();
  const m1 = await mid(id);
  ok('un dedo arrastra', Math.abs(m1[0] - m0[0]) > 50, JSON.stringify([m0, m1]));
  const q = [p[0] + 90, p[1] + 70];
  await send('touchStart', [q, [q[0], q[1] + 200]]); await send('touchEnd', []); await settle();
  const m2 = await mid(id);
  ok('un segundo dedo devuelve el elemento a su sitio', Math.hypot(m2[0] - m0[0], m2[1] - m0[1]) < 2, JSON.stringify([m0, m2]));
  ok('y no queda nada que deshacer', undo && await bar('Deshacer').isDisabled());

  // Un arrastre normal
  await send('touchStart', [p]); await slide([p], [[p[0] + 40, p[1] + 40]]); await send('touchEnd', []); await settle();
  ok('un arrastre completo se queda', Math.abs((await mid(id))[0] - m0[0]) > 20 && !(await bar('Deshacer').isDisabled()));
  await bar('Deshacer').click(); await settle();
  return log;
}

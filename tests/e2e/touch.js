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
  const more = async t => { await bar('Más').click(); await page.locator('.more').getByRole('menuitem', { name: t, exact: true }).click(); await settle(); };
  const palette = page.locator('.palette'), side = page.locator('.side'), services = bar('Mostrar u ocultar servicios'), panel = bar('Mostrar u ocultar el panel lateral');
  const scale = () => page.evaluate(() => +document.querySelector('svg.canvas > g').getAttribute('transform').match(/scale\(([\d.]+)/)[1]);

  await page.locator('.canvas').waitFor({ timeout: 40000 }); await settle(1000);
  const later = page.getByRole('button', { name: 'Decidir más tarde' }); if (await later.isVisible()) await later.click();
  await page.evaluate(() => { window.confirm = () => true; });

  // Pantalla estrecha: los paneles se abren encima, de uno en uno
  ok('al empezar se ve el diagrama', !await palette.isVisible() && !await side.isVisible());
  await services.click(); await settle(); ok('abrir los servicios', await palette.isVisible());
  await panel.click(); await settle(); ok('abrir el panel cierra los servicios', await side.isVisible() && !await palette.isVisible());
  await page.getByRole('button', { name: 'Cerrar panel' }).click(); await settle(); ok('cerrar el panel', !await side.isVisible());
  await more('Nueva');
  const wide = await page.evaluate(() => { const b = document.querySelector('.bar'); return [b.scrollWidth, b.clientWidth]; });
  ok('la barra cabe entera', wide[0] <= wide[1], wide.join(' de '));
  const cut = await page.evaluate(() => [...document.querySelectorAll('.bar button')].filter(e => e.scrollWidth > e.clientWidth + 1).map(e => e.innerText));
  ok('ningún botón de la barra se recorta', cut.length === 0, cut.join());
  const small = await page.evaluate(() => [...document.querySelectorAll('button')].filter(e => e.offsetParent).map(e => [e.innerText || e.ariaLabel, e.getBoundingClientRect()]).filter(([, r]) => r.width < 43.5 || r.height < 43.5).map(([t, r]) => `${t} ${Math.round(r.width)}x${Math.round(r.height)}`));
  ok('los botones son grandes para el dedo', small.length === 0, small.join(', '));
  await page.locator('.template', { hasText: 'Web zonal' }).click(); await settle(600);
  const covered = await page.evaluate(() => { const t = document.querySelector('.canvas-tools').getBoundingClientRect().top; return [...document.querySelectorAll('.node')].filter(e => e.getBoundingClientRect().bottom > t).length; });
  ok('los controles no tapan el diagrama', covered === 0, covered);
  const id = await page.evaluate(() => [...document.querySelectorAll('.node[data-id]')].map(e => e.dataset.id).find(i => i.startsWith('app')));
  const c = await page.locator('.canvas').boundingBox(), cx = c.x + c.width / 2, cy = c.y + c.height / 2;

  // Buscar se cierra sin elegir nada
  const finder = page.locator('dialog.finder'), search = async () => { await bar('Buscar').click(); await finder.waitFor(); await settle(); }, tapAt = async q => { await send('touchStart', [q]); await send('touchEnd', []); await settle(); };
  await search(); const fb = await finder.boundingBox(); await tapAt([fb.x + 6, fb.y + 6]); ok('tocar dentro no cierra Buscar', await finder.isVisible());
  await tapAt([cx, c.y + c.height - 20]); ok('tocar fuera cierra Buscar', !await finder.isVisible()); if (await finder.isVisible()) await page.keyboard.press('Escape');
  await search(); const shut = finder.getByRole('button', { name: 'Cerrar' }); ok('Buscar tiene un botón para cerrar', await shut.count() === 1);
  if (await shut.count()) await shut.click(); else await page.keyboard.press('Escape'); await settle(); ok('y cierra', !await finder.isVisible());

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

  // Rehacer sobrevive a un arrastre interrumpido
  await send('touchStart', [p]); await slide([p], [[p[0] + 40, p[1] + 40]]); await send('touchStart', [[p[0] + 40, p[1] + 40], [p[0] + 40, p[1] + 240]]); await send('touchEnd', []); await settle();
  ok('un gesto interrumpido no borra Rehacer', !await bar('Rehacer').isDisabled());

  // Pulsación larga
  const tap = async q => { await send('touchStart', [q]); await send('touchEnd', []); await settle(); };
  const empty = [c.x + c.width - 14, c.y + 90], menu = page.locator('.menu');
  await send('touchStart', [p]); await settle(900);
  ok('la pulsación larga abre el menú', await menu.count() === 1 && (await menu.innerText()).includes('Traer al frente'));
  await send('touchEnd', []); await settle(1200);
  ok('levantar el dedo no lo cierra', await menu.count() === 1);
  await tap(empty); ok('tocar fuera lo cierra', await menu.count() === 0);
  await send('touchStart', [p]); await slide([p], [[p[0] + 40, p[1] + 40]]); await settle(900);
  ok('arrastrar despacio no abre el menú', await menu.count() === 0);
  await send('touchEnd', []); await settle(); await bar('Deshacer').click(); await settle();

  // Cerca del borde de abajo, el menú cabe entero
  const fits = async () => { const r = await page.locator('.chooser').boundingBox(), w = await page.locator('.canvas-wrap').boundingBox(); return r.y >= w.y && r.y + r.height <= w.y + w.height + 1; };
  const low = [c.x + c.width - 60, c.y + c.height - 30], drop = async to => { const a = await mid(id); await send('touchStart', [a]); await slide([a], [to]); await send('touchEnd', []); await settle(); };
  await drop(low); await tap(empty); await send('touchStart', [low]); await settle(900); await send('touchEnd', []); await settle();
  ok('el menú cabe junto al borde de abajo', await menu.count() === 1 && await fits());
  await page.locator('.menu').getByText('Copiar').click(); await settle(); await send('touchStart', [low]); await settle(900); await send('touchEnd', []); await settle();
  ok('y también con «Pegar aquí»', (await menu.innerText()).includes('Pegar aquí') && await fits());
  await tap(empty); await bar('Deshacer').click(); await settle();

  // Elegir varios
  const many = page.getByRole('button', { name: 'Elegir varios' }), pick = () => page.evaluate(() => [...document.querySelectorAll('.node.is-selected')].map(e => e.dataset.id));
  const others = await page.evaluate(x => [...document.querySelectorAll('.node[data-id]')].map(e => e.dataset.id).filter(i => i !== x).slice(0, 2), id), three = [id, ...others];
  await tap(empty); await many.click(); await settle();
  for (const t of three) await tap(await mid(t));
  ok('elegir tres tocándolos', (await pick()).sort().join() === [...three].sort().join(), (await pick()).join());
  await many.click(); await settle(); ok('al desactivarlo siguen elegidos', (await pick()).length === 3);
  const was = await Promise.all(three.map(mid)); await send('touchStart', [was[0]]); await slide([was[0]], [[was[0][0] + 50, was[0][1] + 30]]); await send('touchEnd', []); await settle();
  const now = await Promise.all(three.map(mid)); ok('se mueven juntos', now.every((n, i) => n[0] - was[i][0] > 20), JSON.stringify([was, now]));
  await bar('Deshacer').click(); await settle(); await tap(empty);

  // Conectar desde el punto, sin acertar de lleno
  const links = () => page.locator('.link').count(), l0 = await links(), target = await page.evaluate(() => [...document.querySelectorAll('.node[data-id]')].map(e => e.dataset.id).find(i => i.startsWith('kv')));
  await tap(await mid(id)); const port = await page.locator('.port').boundingBox(), from = [port.x + port.width / 2 + 16, port.y + port.height / 2], to = await mid(target);
  await send('touchStart', [from]); await slide([from], [to]); await settle(); ok('sale una línea del punto', await page.locator('.rubber').count() === 1);
  await send('touchEnd', []); await settle(); const choose = page.locator('.chooser button').first(); if (await choose.isVisible()) await choose.click(); await settle();
  ok('conectar con el dedo', await links() === l0 + 1, `${l0} -> ${await links()}`);

  // Notas: doble toque para escribir
  await services.click(); await settle(); await page.locator('.service', { hasText: 'Nota' }).first().click(); await settle();
  ok('al elegir un servicio se ve dónde colocarlo', !await palette.isVisible());
  const spot = [cx, c.y + c.height * .7]; await send('touchStart', [spot]); await settle(800); ok('con algo por colocar, la pulsación larga no lo cancela', await menu.count() === 0 && await page.locator('.canvas-note').count() === 1);
  await send('touchEnd', []); await settle(); await page.locator('.note-editor').fill('Hola'); await tap(empty); ok('colocar una nota', await page.locator('.anno').count() === 1 && await page.locator('.note-editor').count() === 0);
  const note = await page.locator('.anno').boundingBox(), n = [note.x + note.width / 2, note.y + note.height / 2];
  await tap(n); await settle(600); for (let i = 0; i < 2; i++) { await send('touchStart', [n]); await send('touchEnd', []); await page.waitForTimeout(60); } await settle();
  ok('un doble toque edita la nota', await page.locator('.note-editor').count() === 1);
  await tap(empty);

  // Cambiar el tamaño de una VNet por el borde derecho, sin acertar de lleno
  const vnet = () => page.locator('[data-id^="vnet"] > .box-frame').first().boundingBox(); let v = await vnet();
  await tap([v.x + 60, v.y + 12]); await send('touchStart', [[v.x + v.width + 8, v.y + v.height / 2]]);
  await slide([[v.x + v.width + 8, v.y + v.height / 2]], [[v.x + v.width + 38, v.y + v.height / 2]]); await send('touchEnd', []); await settle();
  const w = await vnet(); ok('redimensionar una VNet con el dedo', Math.abs(w.width - v.width - 30) < 4 && Math.abs(w.x - v.x) < 2, JSON.stringify([v, w]));

  // Al quedarse sin elementos, «Elegir varios» no se queda puesto
  await more('Nueva'); await page.locator('.template', { hasText: 'Web zonal' }).click(); await settle(600);
  await many.click(); await settle(); await send('touchStart', [[c.x + c.width - 4, c.y + c.height * .8]]); await slide([[c.x + c.width - 4, c.y + c.height * .8]], [[c.x + 4, c.y + 4]]); await send('touchEnd', []); await settle();
  await page.locator('.canvas').focus(); await page.keyboard.press('Delete'); await settle();
  ok('sin elementos se desactiva «Elegir varios»', await page.locator('.node').count() === 0 && await many.getAttribute('aria-pressed') === 'false');
  return log;
}

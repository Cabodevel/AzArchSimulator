// Recorrido completo del editor. Sirve igual para la web y para la app de Windows (WebView2 por CDP).
async (page) => {
  const log = [], shots = page.__shots || '.playwright-mcp/web';
  const ok = (name, cond, extra = '') => { log.push(`${cond ? 'OK  ' : 'FALLA'} ${name} ${cond ? '' : extra}`); };
  page.setDefaultTimeout(8000);
  if (!page.__name) await page.setViewportSize({ width: 1440, height: 860 });
  const errors = []; page.on('pageerror', e => errors.push(e.message));
  const chip = () => page.locator('.verdict-chip').innerText();
  const box = id => page.locator(`[data-id="${id}"]`).first().boundingBox();
  const settle = () => page.waitForTimeout(250);
  const bar = t => page.locator('.bar').getByRole('button', { name: t, exact: true });
  const tab = t => page.getByRole('tab', { name: t }).click();
  const clickNode = async id => { const b = await box(id); await page.mouse.click(b.x + b.width / 2, b.y + 20); await settle(); };
  const place = async (search, x, y) => {
    const q = page.getByPlaceholder('Buscar servicio'); await q.fill(search);
    await page.locator('.service', { hasText: search }).first().click(); await settle(); await page.mouse.click(x, y); await q.fill(''); await settle();
  };
  const drag = async (x1, y1, x2, y2) => { await page.mouse.move(x1, y1); await page.mouse.down(); await page.mouse.move((x1 + x2) / 2, (y1 + y2) / 2, { steps: 4 }); await page.mouse.move(x2, y2, { steps: 4 }); await page.mouse.up(); await settle(); };

  await page.getByText('Buscar servicio').or(page.getByPlaceholder('Buscar servicio')).first().waitFor({ timeout: 40000 });
  // Una ejecución anterior puede haber dejado cambios sin guardar.
  await page.waitForTimeout(800); const later = page.getByRole('button', { name: 'Decidir más tarde' }); if (await later.isVisible()) await later.click();
  await page.evaluate(() => { window.confirm = () => true; });
  await bar('Nueva').click(); await settle();
  await page.locator('.template', { hasText: 'Web zonal' }).click(); await settle();
  ok('plantilla apta', await chip() === 'Apta', await chip());

  // Romper el DNS del private endpoint de SQL
  let id = await page.evaluate(() => [...document.querySelectorAll('[data-id]')].find(e => e.textContent.includes('dns-sql'))?.dataset.id);
  await clickNode(id); await page.locator('.canvas').press('Delete'); await settle();
  ok('sin zona DNS no es apta', await chip() === 'No apta', await chip());
  await tab('Validación');
  const conn = page.locator('.gap', { has: page.locator('button', { hasText: 'Ver traza' }) }).first();
  await conn.locator('summary').click(); await conn.getByRole('button', { name: 'Ver traza' }).first().click(); await settle();
  ok('la traza falla', (await page.locator('.trace-result').innerText()).includes('no llega'), await page.locator('.trace-result').innerText());
  await page.screenshot({ path: shots + '-roto.png' });
  await bar('Deshacer').click(); await settle();
  ok('deshacer arregla veredicto y traza', await chip() === 'Apta' && await page.locator('.trace-result').innerText() === 'El paquete llega.', await chip());
  await page.screenshot({ path: shots + '-traza.png' });
  await page.getByRole('button', { name: 'Cerrar traza' }).click(); await settle();

  // Arreglo de un clic
  await clickNode('sql'); await tab('Propiedades');
  await page.getByLabel('Acceso público').selectOption('enabled'); await settle();
  ok('acceso público no es apto', await chip() !== 'Apta', await chip());
  await tab('Validación');
  const pub = page.locator('.gap', { has: page.locator('button', { hasText: 'Aplicar arreglo' }) }).first();
  await pub.locator('summary').click(); await pub.getByRole('button', { name: 'Aplicar arreglo' }).first().click(); await settle();
  ok('aplicar arreglo', await chip() === 'Apta', await chip());

  // Red: un plan que no admite private endpoint, y una recomendación aplicada
  await clickNode('app'); await tab('Propiedades');
  const sku = page.locator('.side-body').getByLabel('SKU').or(page.locator('.side-body').getByLabel('Plan')).first(), was = await sku.inputValue();
  await sku.fill('F1'); await sku.press('Tab'); await settle();
  await tab('Red');
  ok('un plan sin integración no es apto', await chip() === 'No apta', await chip());
  const broken = page.locator('.net-row.is-fail', { hasText: 'Integración' }).first();
  await broken.locator('summary').click(); await settle();
  ok('la pestaña Red dice qué planes valen', (await broken.innerText()).includes('PremiumV3'), await broken.innerText());
  await page.screenshot({ path: shots + '-red.png' });
  await broken.getByRole('button', { name: 'Ver en el diagrama' }).click(); await settle();
  ok('al seleccionar sigue en Red', await page.getByRole('tab', { name: 'Red', exact: true }).getAttribute('aria-selected') === 'true');
  await bar('Deshacer').click(); await settle();
  ok('deshacer el plan', await chip() === 'Apta' && was !== 'F1', await chip());
  const nodes = () => page.locator('[data-id]').count();
  await place('Key Vault', (await page.locator('.canvas').boundingBox()).x + 30, (await page.locator('.canvas').boundingBox()).y + 30);
  await tab('Red'); const n0 = await nodes();
  const added = await page.evaluate(() => [...document.querySelectorAll('[data-id]')].map(e => e.dataset.id).find(i => i.startsWith('keyvault-')));
  const advice = page.locator(`[data-advice="${added}"]`);
  await advice.locator('summary').click(); await advice.getByRole('button', { name: 'Ver propuesta' }).click(); await settle();
  await page.screenshot({ path: shots + '-red-propuesta.png' });
  await page.locator('.side-body .proposal:visible').getByRole('button', { name: 'Aplicar propuesta' }).click(); await settle();
  ok('aplicar la recomendación', await nodes() > n0 && (await advice.innerText()).includes('Cumple'), await advice.innerText());

  // Construir a mano
  await bar('Nueva').click(); await settle();
  const c = await page.locator('.canvas').boundingBox(); const X = c.x + 260, Y = c.y + 220;
  await place('Virtual network', X, Y); await place('Subnet', X, Y + 10); await place('Virtual Machine', X, Y + 20); await place('Storage', X + 400, Y);
  const parents = await page.evaluate(() => [...document.querySelectorAll('[data-id]')].map(e => e.dataset.id));
  ok('cuatro elementos', parents.length === 4, parents.join());
  const [, , vm] = [0, 0, parents.find(p => p.startsWith('vm'))], st = parents.find(p => p.startsWith('storage'));
  const inside = async () => { const v = await box(vm), s = await box(parents.find(p => p.startsWith('subnet'))); return v.x > s.x && v.x + v.width < s.x + s.width; };
  ok('vm dentro de la subnet', await inside());
  await clickNode(vm); let b, t = await box(st);
  const port = await page.locator('.port').boundingBox();
  await drag(port.x + port.width / 2, port.y + port.height / 2, t.x + t.width / 2, t.y + 30);
  await page.locator('.chooser button').first().click(); await settle();
  ok('conexión creada', await page.locator('.link').count() === 1);
  await page.screenshot({ path: shots + '-manual.png' });
  await clickNode(vm); const hit = () => page.locator(`[data-id="${vm}"] .node-hit`).boundingBox(), img = () => page.locator(`[data-id="${vm}"] image`).boundingBox();
  const h0 = await hit(), i0 = await img();
  await drag(h0.x + h0.width - 5, h0.y + h0.height - 5, h0.x + h0.width * 1.8, h0.y + h0.height * 1.8);
  const h1 = await hit(), i1 = await img();
  ok('redimensionar el icono', h1.width > h0.width * 1.5 && i1.width > i0.width * 1.8 && Math.abs(h1.x - h0.x) < 2, JSON.stringify([h0, h1, i0, i1]));
  await page.screenshot({ path: shots + '-tamano.png' });
  await bar('Deshacer').click(); await settle();
  ok('deshacer el tamaño', Math.abs((await hit()).width - h0.width) < 1);
  // Desde los demás bordes y esquinas
  await clickNode(vm); const h2 = await hit(); await drag(h2.x + 2, h2.y + 2, h2.x - 38, h2.y - 30); const h3 = await hit();
  ok('redimensionar desde la esquina superior izquierda', h3.width > h2.width + 30 && Math.abs(h3.x + h3.width - h2.x - h2.width) < 2 && Math.abs(h3.y + h3.height - h2.y - h2.height) < 2, JSON.stringify([h2, h3]));
  await bar('Deshacer').click(); await settle();
  const netId = parents.find(p => p.startsWith('vnet')), edgeBox = () => page.locator(`[data-id="${netId}"] > .box-frame`).boundingBox(), pick = async () => { const f = await edgeBox(); await page.mouse.click(f.x + 60, f.y + 16); await settle(); };
  await pick(); const f0 = await edgeBox(), v0 = await hit(); await drag(f0.x + 1, f0.y + f0.height / 2, f0.x - 59, f0.y + f0.height / 2); const f1 = await edgeBox();
  ok('redimensionar la VNet por la izquierda', Math.abs(f1.x - f0.x + 60) < 2 && Math.abs(f1.x + f1.width - f0.x - f0.width) < 2 && Math.abs((await hit()).x - v0.x) < 1, JSON.stringify([f0, f1]));
  await drag(f1.x + f1.width / 2, f1.y - 1, f1.x + f1.width / 2, f1.y - 41); const f2 = await edgeBox();
  ok('y por arriba', Math.abs(f2.y - f1.y + 40) < 2 && Math.abs(f2.y + f2.height - f1.y - f1.height) < 2, JSON.stringify([f1, f2]));
  await page.screenshot({ path: shots + '-bordes.png' });
  await bar('Deshacer').click(); await bar('Deshacer').click(); await settle(); ok('deshacer los bordes', Math.abs((await edgeBox()).x - f0.x) < 1 && Math.abs((await edgeBox()).y - f0.y) < 1);
  b = await box(vm); await drag(b.x + b.width / 2, b.y + 25, b.x + b.width / 2 + 60, b.y + 330);
  ok('sacar la vm de la subnet', !(await inside()) || (await box(vm)).y > (await box(parents.find(p => p.startsWith('subnet')))).y + (await box(parents.find(p => p.startsWith('subnet')))).height);
  await tab('Validación'); await settle(); ok('la validación lo señala', await page.locator('.gap').count() > 3);

  // Guardar y volver a abrir
  await page.locator('.canvas').click({ position: { x: 20, y: 20 } }); await tab('Propiedades');
  const name = 'E2E ' + (page.__name || 'web'); await page.locator('#an').fill(name); await page.locator('#an').press('Tab'); await settle();
  await bar('Guardar').click(); await page.locator('.toast').waitFor();
  ok('guardada', (await page.locator('.toast').innerText()).includes('guardada')); await page.locator('.toast button').click();
  await bar('Nueva').click(); await settle(); await bar('Abrir').click(); await settle();
  await page.locator('.sheet .linkish', { hasText: new RegExp('^' + name + '$') }).first().click(); await settle();
  ok('reabierta con sus elementos', await page.locator('[data-id]').count() === 4);
  if (page.__other) { await bar('Abrir').click(); await settle(); ok('ve el proyecto de la otra plataforma', await page.locator('.sheet .linkish', { hasText: new RegExp('^' + page.__other + '$') }).count() > 0); await page.locator('.sheet .linkish', { hasText: new RegExp('^' + page.__other + '$') }).first().click(); await settle(); ok('abre el proyecto de la otra plataforma', await page.locator('[data-id]').count() === 4); }

  // Formato del texto
  id = await page.evaluate(() => [...document.querySelectorAll('.node[data-id]')].find(e => e.dataset.id.startsWith('storage')).dataset.id);
  await clickNode(id); await tab('Propiedades'); await settle();
  await page.getByLabel('Tamaño del texto').selectOption('20'); await page.getByRole('button', { name: 'Cursiva' }).click(); await settle();
  const css = sel => page.locator(sel).first().evaluate(e => { const s = getComputedStyle(e); return [s.fontSize, s.fontStyle, s.fontWeight].join(); });
  ok('formato del icono', await css(`[data-id="${id}"] .node-title`) === '20px,italic,600', await css(`[data-id="${id}"] .node-title`));
  await page.getByRole('button', { name: 'Usar en todos los iconos' }).click(); await settle();
  ok('formato en todos los iconos', await css('[data-id^="vm"] .node-title') === '20px,italic,600');
  const v = await box('vnet-1'); await page.mouse.click(v.x + 60, v.y + 18); await settle();
  await page.getByLabel('Tamaño del texto').selectOption('24'); await page.getByLabel('Color del texto').fill('#b0271f'); await page.getByLabel('Color del texto').dispatchEvent('change'); await settle();
  ok('formato del contenedor', await css('[data-id="vnet-1"] .box-title') === '24px,normal,600' && await page.locator('[data-id="vnet-1"] .box-title').evaluate(e => getComputedStyle(e).fill) === 'rgb(176, 39, 31)', await css('[data-id="vnet-1"] .box-title'));
  await page.screenshot({ path: shots + '-texto.png' });

  // Color de los contenedores. La selección se ve por encima del borde elegido.
  const frame = id => page.locator(`[data-id="${id}"] > .box-frame`).evaluate(e => { const s = getComputedStyle(e); return [s.fill, s.fillOpacity, s.stroke].join('|'); });
  const paint = async (label, hex) => { await page.getByLabel(label).fill(hex); await page.getByLabel(label).dispatchEvent('change'); await settle(); };
  const picked = (await frame('vnet-1')).split('|')[2]; await paint('Color de fondo', '#ffe0b2'); await paint('Color del borde', '#8a3ffc');
  ok('color del contenedor', await frame('vnet-1') === `rgb(255, 224, 178)|1|${picked}`, await frame('vnet-1'));
  await clickNode(id); ok('sin seleccionar se ve su borde', (await frame('vnet-1')).endsWith('rgb(138, 63, 252)'), await frame('vnet-1'));

  // Guardar como
  const source = await page.locator('.bar h1').innerText();
  await bar('Guardar como').click(); await settle();
  const copyName = await page.locator('#copy-name').inputValue();
  await page.locator('#copy-name').fill(source); await page.getByRole('button', { name: 'Guardar nueva versión' }).click(); await settle();
  ok('no admite un nombre repetido', (await page.locator('.sheet[open] .error').innerText()).includes('Ya existe'));
  await page.locator('#copy-name').fill(copyName); await page.getByRole('button', { name: 'Guardar nueva versión' }).click(); await settle();
  ok('sigue en la nueva versión', await page.locator('.bar h1').innerText() === copyName && copyName !== source, copyName);
  await page.locator('.toast button').click();
  await bar('Abrir').click(); await settle();
  await page.locator('.sheet[open] .linkish').filter({ hasText: new RegExp('^' + source + '$') }).first().click(); await settle();
  ok('la original no ha cambiado', await css(`[data-id="${id}"] .node-title`) === '12px,normal,600', await css(`[data-id="${id}"] .node-title`));
  await bar('Abrir').click(); await settle(); await page.locator('.sheet[open] .linkish').filter({ hasText: new RegExp('^' + copyName + '$') }).first().click(); await settle();
  ok('la copia conserva el formato', await css(`[data-id="${id}"] .node-title`) === '20px,italic,600');

  // Líneas: curvar, mover los extremos, cambiar de destino
  await bar('Nueva').click(); await settle();
  await place('Virtual Machine', c.x + 160, c.y + 160); await place('Storage', c.x + 560, c.y + 160); await place('Key Vault', c.x + 560, c.y + 480);
  const [n1, n2, n3] = await page.evaluate(() => [...document.querySelectorAll('.node[data-id]')].map(e => e.dataset.id));
  const at = async (sel, i = 0) => { const q = await page.locator(sel).nth(i).boundingBox(); return [q.x + q.width / 2, q.y + q.height / 2]; };
  await clickNode(n1); let q = await box(n2);
  await drag(...await at('.port'), q.x + q.width / 2, q.y + 30);
  await page.locator('.chooser button', { hasText: 'Tráfico' }).first().click(); await settle();
  const d0 = () => page.locator('.link path').first().getAttribute('d'), before = await d0();
  let g = await at('.route-add'); await drag(...g, g[0], g[1] + 150);
  ok('curvar la línea', await page.locator('.route-bend').count() === 1 && await d0() !== before && Math.abs((await at('.route-bend'))[1] - g[1] - 150) < 3);
  g = await at('.route-add', 1); await drag(...g, g[0] + 40, g[1] + 60);
  ok('segundo punto de curva', await page.locator('.route-bend').count() === 2);
  q = await box(n1); await drag(...await at('[data-end=start]'), q.x + q.width / 2, q.y + q.height + 12);
  ok('mover el inicio', await page.getByLabel('Sale por').inputValue() === 'bottom', await page.getByLabel('Sale por').inputValue());
  await page.screenshot({ path: shots + '-lineas.png' });
  g = await at('.route-bend', 1); await page.mouse.dblclick(...g); await settle();
  ok('doble clic quita el punto', await page.locator('.route-bend').count() === 1);
  q = await box(n3); await drag(...await at('[data-end=end]'), q.x + 45, q.y + 40);
  ok('llevar el final a otro elemento', (await page.locator('.panel-head p:visible').innerText()).includes('a ' + n3), await page.locator('.panel-head p:visible').innerText());
  await page.getByLabel('Forma').selectOption('Elbow'); await page.getByLabel('Llega por').selectOption('left'); await settle();
  await page.screenshot({ path: shots + '-angulos.png' });
  const label = () => page.locator('.link text').first().evaluate(e => { const s = getComputedStyle(e); return [s.fontSize, s.fontStyle, s.fontWeight, s.fill].join('|'); });
  await page.getByLabel('Puerto').fill('443'); await page.getByLabel('Puerto').press('Tab'); await settle();
  ok('texto de línea predeterminado', (await label()).startsWith('11px|normal|400'), await label());
  await page.getByLabel('Tamaño del texto').selectOption('20'); await page.getByRole('button', { name: 'Negrita' }).click(); await page.getByRole('button', { name: 'Cursiva' }).click();
  await page.getByLabel('Color del texto').fill('#b0271f'); await page.getByLabel('Color del texto').dispatchEvent('change'); await settle();
  ok('formato del texto de la línea', await label() === '20px|italic|600|rgb(176, 39, 31)', await label());
  await page.screenshot({ path: shots + '-textolinea.png' });
  await page.getByRole('button', { name: 'Restablecer', exact: true }).click(); await settle();
  ok('restablecer el texto de la línea', (await label()).startsWith('11px|normal|400'), await label());
  await bar('Deshacer').click(); await settle();
  const shaped = await d0();

  // Exportar imagen
  await page.evaluate(() => { const o = URL.createObjectURL; URL.createObjectURL = b => { if (b.type === 'image/png') window.__png = b; return o.call(URL, b); }; });
  const png = async (transparent, file) => {
    await bar('Exportar').click(); await settle();
    await page.getByLabel('Fondo transparente').setChecked(transparent);
    const wait = page.waitForEvent('download', { timeout: 8000 }).catch(() => null);
    await page.getByRole('button', { name: 'Descargar imagen PNG' }).click();
    const got = await wait; await settle();
    if (got && !page.__name) await got.saveAs(file);
    return await page.evaluate(async () => {
      const m = await createImageBitmap(window.__png), k = new OffscreenCanvas(m.width, m.height).getContext('2d'); k.drawImage(m, 0, 0);
      const px = k.getImageData(0, 0, m.width, m.height).data; let blue = 0, seen = 0, pink = 0;
      for (let i = 0; i < px.length; i += 4) { if (px[i + 3] > 0) seen++; if (px[i + 3] > 200 && px[i + 2] > 180 && px[i] < 90) blue++; if (px[i] > 240 && px[i + 1] < 20 && px[i + 2] > 150) pink++; }
      return { w: m.width, h: m.height, corner: [...px.slice(0, 4)].join(), blue, pink, seen: seen / (m.width * m.height) };
    });
  };
  const clear = await png(true, '.playwright-mcp/transparente.png'), solid = await png(false, '.playwright-mcp/blanco.png');
  ok('imagen transparente', clear.corner === '0,0,0,0' && clear.seen < .5 && clear.blue > 500, JSON.stringify(clear));
  ok('imagen con fondo', solid.corner === '255,255,255,255' && solid.seen === 1 && solid.blue > 500, JSON.stringify(solid));
  ok('exportar no altera el lienzo', await d0() === shaped && await page.locator('svg.canvas').count() === 1);
  for (let i = 0; i < 12 && await page.getByLabel('Forma').inputValue() !== 'Curve'; i++) { await bar('Deshacer').click(); await settle(); }
  ok('deshacer el trazado', await page.getByLabel('Forma').inputValue() === 'Curve');

  // Anotaciones y texto libre
  await bar('Nueva').click(); await settle();
  await place('Virtual Machine', c.x + 420, c.y + 330); await place('Key Vault', c.x + 700, c.y + 330);
  const [m1, m2] = await page.evaluate(() => [...document.querySelectorAll('.node[data-id]')].map(e => e.dataset.id));
  await clickNode(m1); q = await box(m2); await drag(...await at('.port'), q.x + q.width / 2, q.y + 30);
  await page.locator('.chooser button', { hasNotText: 'Tráfico' }).first().click(); await settle();
  await page.getByLabel('Texto', { exact: true }).fill('réplica de datos'); await page.getByLabel('Texto', { exact: true }).press('Tab'); await settle();
  ok('texto libre en una línea que no es de tráfico', !(await page.locator('.link').first().getAttribute('class')).includes('link-traffic') && await page.locator('.link text').innerHTML() === 'réplica de datos');
  const verdict = await chip();
  const nbox = async i => page.locator(`[data-note="${i}"] path`).last().boundingBox();
  const note = async (name, x, y, text) => {
    await page.locator('.service').getByText(name, { exact: true }).click(); await settle(); await page.mouse.click(c.x + x, c.y + y); await settle();
    if (text) { await page.keyboard.type(text); await page.mouse.click(c.x + 5, c.y + 5); await settle(); }
    return await page.evaluate(() => [...document.querySelectorAll('[data-note]')].map(e => e.dataset.note));
  };
  await note('Marco de zona', 420, 340, 'Zona de aplicación');
  await note('Texto', 110, 40, 'Título del diseño'); await note('Nota', 110, 130, 'Revisión pendiente:\nla copia de seguridad todavía no está decidida y hay que hablarlo con el equipo de operación antes de junio');
  await note('Cuadro explicativo', 720, 330, 'Guarda los secretos'); await note('Globo', 425, 320, 'Aquí corre la aplicación');
  await note('Rectángulo', 90, 330, 'Rectángulo'); await note('Rectángulo redondeado', 90, 430, 'Redondeado'); await note('Elipse', 90, 540, 'Elipse');
  await note('Rombo', 260, 540, '¿Sí?'); await note('Cilindro', 420, 560, 'Datos'); await note('Flecha', 560, 540); await note('Línea', 560, 580);
  await note('Número de paso', 330, 60); const all = await note('Número de paso', 380, 60);
  ok('todas las anotaciones', all.length === 14, all.join());
  ok('los pasos se numeran', (await page.locator('.anno-step text').allInnerTexts()).join() === '1,2' || (await page.locator('.anno-step text').evaluateAll(e => e.map(x => x.textContent))).join() === '1,2');
  ok('las notas no cambian el veredicto', await chip() === verdict);
  const fitted = await page.evaluate(() => { const g = document.querySelector('.anno-note'), p = g.querySelector('path').getBoundingClientRect(), t = g.querySelector('text').getBoundingClientRect(); return { lines: g.querySelectorAll('tspan').length, ok: t.left >= p.left && t.right <= p.right && t.bottom <= p.bottom }; });
  ok('el texto se ajusta a la nota y la nota crece', fitted.ok && fitted.lines >= 5, JSON.stringify(fitted));
  await page.screenshot({ path: shots + '-notas.png' });
  await note('Texto', 640, 700); await page.keyboard.press('Escape'); await settle(); await note('Texto', 640, 700); await page.mouse.click(c.x + 5, c.y + 5); await settle();
  ok('un texto vacío desaparece', await page.locator('[data-note]').count() === 14);
  const ball = all.find(i => i.startsWith('callout')), shape = () => page.locator(`[data-note="${ball}"] path`).first().getAttribute('d');
  const s0 = await shape(), start0 = s0.split('L')[0]; q = await box(m1);
  await drag(q.x + q.width / 2, q.y + 20, q.x + q.width / 2 - 60, q.y + 60);
  ok('la punta del globo sigue al icono', await shape() !== s0 && (await shape()).split('L')[0] === start0);
  const rect = all.find(i => i.startsWith('rectangle')); let rb = await nbox(rect);
  await page.mouse.click(rb.x + 15, rb.y + 12); await settle(); await drag(...await at('.note-size'), rb.x + rb.width + 40, rb.y + rb.height + 10);
  ok('redimensionar una forma', (await nbox(rect)).width > rb.width + 25);
  const arrow = all.find(i => i.startsWith('arrow')); rb = await nbox(arrow); await page.mouse.click(rb.x + rb.width / 3, rb.y + rb.height / 2); await settle();
  q = await box(m2); await drag(...await at('[data-tip=end]'), q.x + q.width / 2, q.y + q.height - 5);
  ok('enganchar una flecha', (await page.locator('.hint', { hasText: 'extremos' }).count()) === 1 && await page.locator(`[data-note="${arrow}"] path`).getAttribute('marker-end') !== null);
  await page.locator('.canvas').press('Control+d'); await settle(); ok('duplicar', await page.locator('[data-note]').count() === 15);
  await page.locator('.canvas').press('Delete'); await settle(); ok('eliminar', await page.locator('[data-note]').count() === 14);
  rb = await nbox(rect); await page.mouse.dblclick(rb.x + 20, rb.y + 20); await settle();
  await page.locator('.note-editor').fill('Se descarta'); await page.keyboard.press('Escape'); await settle();
  ok('Esc cancela la edición', (await page.locator(`[data-note="${rect}"]`).textContent()).includes('Rectángulo'));
  await page.getByLabel('Color de relleno').fill('#ffe0e0'); await page.getByLabel('Color de relleno').dispatchEvent('change'); await settle();
  ok('color de relleno', await page.locator(`[data-note="${rect}"] path`).first().getAttribute('fill') === '#ffe0e0');
  await page.getByLabel('Anotaciones', { exact: true }).uncheck(); await settle(); ok('ocultar la capa', await page.locator('[data-note]').count() === 0);
  await page.getByLabel('Anotaciones', { exact: true }).check(); await settle();
  const drawn = () => page.locator('.anno').evaluateAll(e => e.map(x => x.innerHTML).join()), art = await drawn();
  const nc = await png(true, '.playwright-mcp/notas-transparente.png'), ns = await png(false, '.playwright-mcp/notas-blanco.png');
  ok('las anotaciones salen en la imagen', nc.corner === '0,0,0,0' && ns.seen === 1 && nc.seen > .15, JSON.stringify([nc, ns]));
  const noteName = 'E2E notas ' + (page.__name || 'web');
  await page.mouse.click(c.x + 5, c.y + 5); await tab('Propiedades'); await page.locator('#an').fill(noteName); await page.locator('#an').press('Tab'); await settle();
  await bar('Guardar').click(); await settle(); await bar('Nueva').click(); await settle(); await bar('Abrir').click(); await settle();
  await page.locator('.sheet[open] .linkish').filter({ hasText: new RegExp('^' + noteName + '$') }).first().click(); await settle(); await settle();
  ok('reabrir conserva las anotaciones', await drawn() === art && await page.locator('.save-state').innerText() === 'Guardado');

  // Propuesta sobre un diseño vacío, con un modelo simulado (en Windows no hay peticiones que interceptar)
  if (!page.__name) {
    const reply = body => route => route.fulfill({ contentType: 'application/json', body: JSON.stringify(body) });
    await page.route('**/api/ai/propose', reply({ errors: [], rounds: 1, proposal: { summary: 'Prueba', add: [{ id: 'v', service: 'vnet', name: 'vnet-prueba' }, { id: 'k', service: 'keyVault', name: 'kv-prueba' }] } }));
    await bar('Nueva').click(); await settle();
    const welcome = page.locator('.canvas-empty'), empty = await welcome.isVisible();
    await tab('Reglas'); await tab('Asistente'); await page.locator('#ask').fill('prueba');
    const go = page.getByRole('button', { name: 'Proponer cambios' });
    // Necesita algún modelo disponible en el equipo, aunque no se llega a llamar.
    if (await go.isEnabled()) {
      await go.click(); await page.locator('.proposal').waitFor(); await settle();
      ok('la propuesta se ve sin la bienvenida encima', empty && await welcome.count() === 0 && await page.locator('.node[data-id]').count() > 0);
      await page.screenshot({ path: shots + '-propuesta.png' });
      await page.getByRole('button', { name: 'Descartar', exact: true }).click(); await settle();
      ok('al descartarla vuelve la bienvenida', await welcome.isVisible());
    }
    await page.unroute('**/api/ai/propose'); await tab('Propiedades');
  }

  // Exportar código
  await bar('Nueva').click(); await settle(); await page.locator('.template', { hasText: 'Web zonal' }).click(); await settle();
  await page.evaluate(() => { const o = URL.createObjectURL; URL.createObjectURL = b => { if (b.type === 'application/zip') window.__zip = b; return o.call(URL, b); }; });
  const design = await d0();
  await bar('Exportar').click(); await settle();
  const sheet = page.locator('.sheet[open]');
  for (const [format, main] of [['Bicep', 'main.bicepparam'], ['Terraform', 'providers.tf']]) {
    await page.getByLabel('Formato', { exact: true }).selectOption(format); await settle();
    const wait = page.waitForEvent('download', { timeout: 8000 }).catch(() => null);
    await sheet.getByRole('button', { name: 'Descargar proyecto' }).click(); await wait; await settle();
    const names = await page.evaluate(async () => new TextDecoder('latin1').decode(await window.__zip.arrayBuffer()));
    ok(`descarga en ${format}`, names.startsWith('PK') && names.includes(main) && names.includes('PENDIENTE.md'), names.slice(0, 80));
  }
  ok('resumen del código', /\d+ recursos generados, 1\d datos por rellenar y 3 elementos sin generar/.test(await page.locator('[data-iac=summary]').innerText()), await page.locator('[data-iac=summary]').innerText());
  await page.getByLabel('Formato', { exact: true }).selectOption('Bicep'); await settle();
  const local = sheet.getByText('Comprobar el código en este equipo');
  if (await local.count()) {
    await local.click(); await settle();
    // Solo si este equipo tiene Bicep.
    const compile = sheet.getByRole('button', { name: 'Compilar', exact: true });
    if (await compile.count()) {
      await compile.click();
      const done = await sheet.getByText('El código compila.', { exact: true }).waitFor({ timeout: 60000 }).then(() => true, () => false);
      ok('compilar con Bicep', done, await sheet.innerText());
    } else ok('dice cómo instalar Bicep', await sheet.getByRole('link', { name: 'Cómo instalar Bicep' }).isVisible());
  }
  await page.screenshot({ path: shots + '-codigo.png' });
  await page.keyboard.press('Escape'); await settle();
  ok('exportar código no altera el diseño', await d0() === design && await page.locator('.sheet[open]').count() === 0);

  // Descarga del informe
  await tab('Validación');
  const dl = page.waitForEvent('download', { timeout: 6000 }).catch(() => null);
  await page.getByRole('button', { name: 'Descargar informe' }).click();
  const d = await dl; ok('descarga del informe', !!d, 'sin evento de descarga');

  // Pods dentro de AKS
  await bar('Nueva').click(); await settle();
  await place('Virtual network', X + 70, Y + 80); await place('Subnet', X + 70, Y + 90); await place('Kubernetes', X + 70, Y + 100);
  const kind = () => page.locator('[data-id="aks-1"]').getAttribute('class');
  let k = await box('aks-1'); await page.mouse.click(k.x + 40, k.y + 14); await settle(); await tab('Propiedades');
  ok('aks se dibuja como contenedor', (await kind()).startsWith('box'));
  await page.getByRole('button', { name: 'Mostrar como icono' }).click(); await settle();
  ok('aks vacío vuelve a ser un icono', (await kind()).startsWith('node'));
  k = await box('aks-1'); await place('Pod de AKS', k.x + k.width / 2, k.y + 30);
  k = await box('aks-1'); const pod = await box('pod-1');
  ok('un pod abre el clúster y queda dentro', (await kind()).startsWith('box') && pod.x > k.x && pod.y > k.y && pod.x + pod.width < k.x + k.width && pod.y + pod.height < k.y + k.height, JSON.stringify([k, pod]));
  await page.screenshot({ path: shots + '-pods.png' });


  // Menú del botón derecho
  await bar('Nueva').click(); await settle();
  await place('Kubernetes', X + 40, Y + 60); await place('Management group', X + 260, Y + 60); await place('Suscripción', X + 260, Y + 70);
  const order = () => page.evaluate(() => [...document.querySelectorAll('.box[data-id]')].map(e => e.dataset.id).join());
  const menu = t => page.locator('.menu').getByRole('menuitem', { name: t });
  const right = async (x, y) => { await page.mouse.click(x, y, { button: 'right' }); await settle(); };
  k = await box('aks-1'); const spot = [k.x + 30, k.y + k.height - 20];
  await right(...spot); ok('el botón derecho abre el menú', await page.locator('.menu button').count() === 4, await order());
  await menu('Traer al frente').click(); await settle(); ok('traer al frente', (await order()).endsWith('aks-1'), await order());
  await right(...spot); await page.screenshot({ path: shots + '-menu.png' }); await menu('Enviar al fondo').click(); await settle(); ok('enviar al fondo', (await order()).startsWith('aks-1'), await order());
  await right(...spot); await menu('Copiar').click(); await settle();
  await right(c.x + 200, c.y + 640); await menu('Pegar aquí').click(); await settle(); ok('copiar y pegar', await page.locator('[data-id="aks-2"]').count() === 1);
  await page.keyboard.press('Control+v'); await settle(); ok('pegar con el teclado', await page.locator('[data-id="aks-3"]').count() === 1);
  await page.keyboard.press('Delete'); await settle(); await right(...spot); await menu('Eliminar').click(); await settle();
  ok('eliminar desde el menú', await page.locator('[data-id^="aks"]').count() === 1 && await page.locator('.menu').count() === 0);

  {
    // Diagrama limpio: líneas, varios elementos a la vez, tamaños y cuadrícula
    await bar('Nueva').click(); await settle();
    await page.locator('.template', { hasText: 'Web zonal' }).click(); await settle();
    const tool = t => page.locator('.canvas-tools').getByRole('button', { name: t, exact: true });
    const lines = () => page.evaluate(() => [...document.querySelectorAll('.link path')].map(p => p.getAttribute('d')).join('|'));
    // Líneas que pasan sobre un icono que no es suyo, midiendo el dibujo real.
    const stepped = () => page.evaluate(() => {
      const boxes = [...document.querySelectorAll('.node .node-hit')].map(e => ({ id: e.closest('[data-id]').dataset.id, r: e.getBoundingClientRect() }));
      let n = 0;
      for (const p of document.querySelectorAll('.link path')) {
        const m = p.getScreenCTM(), len = p.getTotalLength(), over = new Map();
        for (let d = 0; d <= len; d += 4) {
          const q = p.getPointAtLength(d).matrixTransform(m);
          for (const b of boxes) if (q.x > b.r.left + 2 && q.x < b.r.right - 2 && q.y > b.r.top + 2 && q.y < b.r.bottom - 2) over.set(b.id, d);
        }
        const ends = [0, len].map(d => { const q = p.getPointAtLength(d).matrixTransform(m); return boxes.filter(b => q.x > b.r.left - 3 && q.x < b.r.right + 3 && q.y > b.r.top - 3 && q.y < b.r.bottom + 3).map(b => b.id); }).flat();
        n += [...over.keys()].filter(i => !ends.includes(i)).length;
      }
      return n;
    });
    await page.screenshot({ path: shots + '-lineas-antes.png' });
    const before = await lines(), dirty = await stepped();
    await tool('Líneas limpias').click(); await settle();
    ok('las líneas limpias no pisan iconos', await stepped() === 0 && dirty > 0 && await lines() !== before, `${dirty} -> ${await stepped()}`);
    await page.screenshot({ path: shots + '-lineas-despues.png' });
    await tool('Líneas limpias').click(); await settle(); ok('apagarlas devuelve el dibujo anterior', await lines() === before);
    await tool('Líneas limpias').click(); await tool('Ordenar').click(); await tool('Ajustar').click(); await settle();
    ok('ordenadas, siguen limpias y el diseño apto', await stepped() === 0 && await chip() === 'Apta', `${await stepped()} ${await chip()}`);
    await clickNode('app'); ok('al seleccionar se atenúan las demás', await page.locator('.link.is-dim').count() > 0 && await page.locator('.link.is-near').count() > 0);
    await page.screenshot({ path: shots + '-lineas-foco.png' });
    const image = () => page.evaluate(async () => {
      const mod = await import('./_content/ArchSimulator.Shared/arch.js'), real = URL.createObjectURL; let png;
      URL.createObjectURL = b => { if (b.type === 'image/png') png = b; return real(b); };
      try { await mod.exportPng('x.png', false, false, 1); } finally { URL.createObjectURL = real; }
      return [...new Uint8Array(await crypto.subtle.digest('SHA-256', await png.arrayBuffer()))].join();
    });
    await tool('Cuadrícula').click(); await settle(); const busy = await image();
    await tool('Cuadrícula').click(); await page.mouse.click(c.x + 5, c.y + 300); await settle();
    ok('la imagen no lleva selección, atenuado ni cuadrícula', await page.locator('.is-dim').count() === 0 && await image() === busy);

    await bar('Nueva').click(); await settle();
    for (const [i, s] of ['Virtual Machine', 'Key Vault', 'Storage'].entries()) await place(s, X + i * 170, Y + i * 45);
    const ids = await page.evaluate(() => [...document.querySelectorAll('.node[data-id]')].map(e => e.dataset.id));
    await page.keyboard.press('Escape'); await page.mouse.click(c.x + 20, c.y + 20); await settle();
    await page.keyboard.down('Control'); await drag(X - 120, Y - 90, X + 460, Y + 190); await page.keyboard.up('Control'); await settle();
    ok('el recuadro elige los tres', await page.locator('.node.is-selected').count() === 3, `${await page.locator('.node.is-selected').count()}`);
    await page.screenshot({ path: shots + '-varios.png' });
    const tops = async () => (await Promise.all(ids.map(async i => Math.round((await box(i)).y))));
    const crooked = await tops();
    await page.locator('.side-body').getByRole('button', { name: 'Medio', exact: true }).click(); await settle();
    ok('alinear', new Set(await tops()).size === 1, (await tops()).join());
    await page.locator('.side-body').getByRole('button', { name: 'En horizontal' }).click(); await settle();
    await bar('Deshacer').click(); await bar('Deshacer').click(); await settle(); ok('deshacer lo alineado', (await tops()).join() === crooked.join(), (await tops()).join());
    let one = await box(ids[1]); const pre = await box(ids[0]);
    await drag(one.x + 50, one.y + 30, one.x + 50, one.y + 130); ok('arrastrar uno mueve los tres', (await box(ids[0])).y > pre.y + 80);
    one = await box(ids[1]); await page.keyboard.down('Control'); await page.mouse.click(one.x + 50, one.y + 30); await page.keyboard.up('Control'); await settle();
    ok('Ctrl+clic quita uno', await page.locator('.node.is-selected').count() === 2);

    await clickNode(ids[0]); const g0 = await page.locator(`[data-id="${ids[0]}"] .node-hit`).boundingBox();
    await drag(g0.x + g0.width - 5, g0.y + g0.height - 5, g0.x + g0.width * 1.5, g0.y + g0.height * 1.5);
    await tab('Propiedades'); await page.getByRole('button', { name: 'Usar este tamaño en todos los iconos' }).click(); await settle();
    const widths = await Promise.all(ids.map(async i => page.locator(`[data-id="${i}"] .node-hit`).getAttribute('width')));
    ok('todos los iconos del mismo tamaño', new Set(widths).size === 1 && +widths[0] > 125, widths.join());
    await tool('Cuadrícula').click(); await settle(); ok('cuadrícula visible', await page.locator('.grid-line').count() === 1);
    const at = i => page.evaluate(i => document.querySelector(`[data-id="${i}"]`).getAttribute('transform').match(/-?[\d.]+/g).map(Number), i);
    one = await box(ids[2]); await drag(one.x + 50, one.y + 30, one.x + 113, one.y + 171);
    const p2 = await at(ids[2]), w2 = await page.evaluate(i => +document.querySelector(`[data-id="${i}"] .node-hit`).getAttribute('width'), ids[2]);
    const off = v => Math.abs(v / 24 - Math.round(v / 24)) * 24, others = await Promise.all(ids.slice(0, 2).map(at));
    ok('el icono encaja en la cuadrícula o con otro', off(p2[0] + w2 / 2) < .2 || others.some(o => Math.abs(o[0] - p2[0]) < .2), p2.join());
    await page.screenshot({ path: shots + '-cuadricula.png' }); await tool('Cuadrícula').click(); await settle();

    // Un diagrama grande sigue respondiendo
    const big = { schemaVersion: 1, id: 'grande', name: 'Grande', cleanLines: true, nodes: [], links: [] };
    for (let i = 0; i < 150; i++) big.nodes.push({ id: 'n' + i, service: 'vm', name: 'n' + i, x: i % 15 * 152, y: Math.floor(i / 15) * 132, w: 104, h: 84 });
    for (let i = 0; i < 200; i++) { const f = i * 37 % 150, to = (i * 53 + 11 + Math.floor(i / 150) * 7) % 150; if (f !== to) big.links.push({ id: `l${i}`, kind: 'traffic', from: 'n' + f, to: 'n' + to }); }
    await bar('Abrir').click(); await settle();
    let t0 = Date.now();
    await page.locator('.sheet[open] input[type=file]').setInputFiles({ name: 'grande.json', mimeType: 'application/json', buffer: Buffer.from(JSON.stringify(big)) });
    await page.locator('[data-id="n149"]').waitFor({ timeout: 60000 }); const opened = Date.now() - t0;
    await page.locator('.canvas[aria-busy=false]').waitFor({ timeout: 90000 }); const traced = Date.now() - t0;
    ok('las líneas del diagrama grande tampoco pisan iconos', await stepped() === 0);
    t0 = Date.now(); one = await box('n70'); await drag(one.x + 20, one.y + 10, one.x + 60, one.y + 40); const dragged = Date.now() - t0;
    log.push(`INFO  150 iconos y ${big.links.length} líneas: abrir ${opened} ms, todas las líneas ${traced} ms, arrastrar y soltar ${dragged} ms`);
    await page.screenshot({ path: shots + '-grande.png' });
  }

  // Validación guiada
  {
    const next = page.locator('.next'), missing = page.locator('.missing'), note = page.locator('.impact:visible');
    const prop = async (id, label, value) => { await clickNode(id); await tab('Propiedades'); await page.getByLabel(label, { exact: true }).selectOption(value); await settle(); };
    await bar('Nueva').click(); await settle(); await page.locator('.template', { hasText: 'Web zonal' }).click(); await settle(); await tab('Validación');
    ok('sin gaps graves no hay nada urgente', (await next.innerText()).includes('Nada urgente'), await next.innerText());
    await prop('sql', 'Acceso público', 'enabled'); await prop('sql', 'Autenticación con claves o contraseñas', 'enabled'); await prop('kv', 'Acceso público', 'enabled'); await tab('Validación'); await next.locator('li').first().waitFor();
    ok('dice qué hacer primero', await next.locator('li').count() > 0 && await next.locator('li').count() <= 3 && await chip() === 'No apta', await next.innerText());
    await page.screenshot({ path: shots + '-guiada.png' });
    await page.getByRole('button', { name: 'Ver los arreglos juntos' }).click(); await settle();
    ok('enseña el efecto antes de aplicar', (await note.innerText()).includes('a «Apta»') && await page.locator('.diff .chg:visible').count() === 2 && await chip() === 'No apta', await page.locator('.proposal:visible').innerText());
    await page.screenshot({ path: shots + '-guiada-previa.png' });
    await page.getByRole('button', { name: 'Aplicar propuesta' }).click(); await settle();
    ok('arregla todo y cuenta la mejora', await chip() === 'Apta' && (await note.innerText()).includes('Cierra'), await chip());
    await bar('Deshacer').click(); await settle();
    ok('se deshace de una vez', await chip() === 'No apta' && await note.count() === 0, await chip());
    await bar('Rehacer').click(); await settle();
    await prop('kv', 'Acceso público', ''); await page.locator('.canvas').press('Escape'); await tab('Validación');
    ok('un dato sin declarar no tiene arreglo conjunto', await page.getByRole('button', { name: 'Ver los arreglos juntos' }).count() === 0 && await chip() !== 'Apta', await chip());
    await missing.getByRole('button', { name: 'Rellenar datos' }).click(); await settle();
    await missing.getByLabel('Acceso público').selectOption('disabled'); await settle();
    ok('el formulario declara el dato y conserva el campo', await chip() === 'Apta' && await missing.getByLabel('Acceso público').inputValue() === 'disabled', await chip());
    await page.screenshot({ path: shots + '-guiada-datos.png' });
    await missing.getByRole('button', { name: 'Cerrar formulario' }).click(); await settle();
    ok('sin datos pendientes desaparece el formulario', await missing.count() === 0);
  }

  // Ángulos rectos: el punto de un tramo mueve el tramo entero
  {
    const c = await page.locator('.canvas').boundingBox(), dots = page.locator('.route-add'), mid = async i => { const b = await dots.nth(i).boundingBox(); return [b.x + b.width / 2, b.y + b.height / 2]; };
    // Esquinas del dibujo en píxeles de pantalla, sin los puntos intermedios de cada curva.
    const corners = () => page.locator('.link path').first().evaluate(e => {
      const n = e.getAttribute('d').match(/-?[\d.]+/g).map(Number), m = e.getScreenCTM(), pts = [];
      for (let i = 0; i + 1 < n.length; i += 6) { const q = new DOMPoint(n[i], n[i + 1]).matrixTransform(m), l = pts.at(-1); if (!l || Math.hypot(l[0] - q.x, l[1] - q.y) > 1) pts.push([q.x, q.y]); }
      return pts;
    });
    const spikes = pts => pts.filter((p, i) => i > 1 && (pts[i - 1][0] - pts[i - 2][0]) * (p[0] - pts[i - 1][0]) + (pts[i - 1][1] - pts[i - 2][1]) * (p[1] - pts[i - 1][1]) < -1).length;
    await bar('Nueva').click(); await settle(); await place('Virtual Machine', c.x + 160, c.y + 300); await place('Storage', c.x + 620, c.y + 300);
    const [a, b] = await page.evaluate(() => [...document.querySelectorAll('.node[data-id]')].map(e => e.dataset.id)), to = await box(b);
    await clickNode(a); const port = await page.locator('.port').boundingBox(); await drag(port.x + 5, port.y + 5, to.x + to.width / 2, to.y + 30);
    await page.locator('.chooser button', { hasText: 'Tráfico' }).first().click(); await settle(); await page.getByLabel('Forma').selectOption('Elbow'); await settle();
    const g = await mid(0); await drag(...g, g[0], g[1] - 130); const up = await corners();
    ok('arrastrar una línea recta la mueve entera', spikes(up) === 0 && up.some((p, i) => i && Math.abs(p[1] - g[1] + 130) < 3 && Math.abs(up[i - 1][1] - p[1]) < 1 && Math.abs(p[0] - up[i - 1][0]) > 250), JSON.stringify(up));
    await page.screenshot({ path: shots + '-tramo.png' });
    const n = await dots.count(), tops = []; for (let i = 0; i < n; i++) tops.push(await mid(i));
    const top = tops.reduce((x, y) => y[1] < x[1] ? y : x); await drag(...top, top[0], g[1] + 3);
    ok('al alinearla vuelve a ser recta', (await corners()).every(p => Math.abs(p[1] - g[1]) < 2) && await dots.count() === 1, JSON.stringify(await corners()));
    await page.getByLabel('Forma').selectOption('Curve'); await page.getByRole('button', { name: 'Líneas limpias' }).click(); await settle();
    const l = await mid(0); await drag(...l, l[0], l[1] + 110); const down = await corners();
    ok('también con las líneas limpias', spikes(down) === 0 && down.some(p => Math.abs(p[1] - l[1] - 110) < 3), JSON.stringify(down));
    // Al mover un icono, la línea hecha a mano no se queda donde estaba.
    for (const [who, dx, dy] of [[a, 90, 0], [a, -60, 70], [b, -110, 0], [b, 60, -80]]) {
      const from = await box(who); await drag(from.x + from.width / 2, from.y + 20, from.x + from.width / 2 + dx, from.y + 20 + dy); const after = await corners();
      ok(`la línea sigue al icono (${who} ${dx} ${dy})`, spikes(after) === 0 && after.some((p, i) => i && Math.abs(p[1] - l[1] - 110) < 3 && Math.abs(after[i - 1][1] - p[1]) < 1), JSON.stringify(after));
    }
    await page.screenshot({ path: shots + '-sigue.png' });
  }

  // Buscador y atajos
  {
    const finder = page.locator('dialog.finder'), q = page.locator('#finder-q'), option = page.locator('.finder-item[aria-selected=true]');
    const find = async text => { await page.keyboard.press('Control+k'); await finder.waitFor(); await q.fill(text); await settle(); };
    await bar('Nueva').click(); await settle(); await page.locator('.template', { hasText: 'Web zonal' }).click(); await settle();
    await find('SQL-WEB'); ok('encuentra un elemento', (await option.innerText()).includes('sql-web'), await finder.innerText());
    await page.screenshot({ path: shots + '-buscador.png' });
    await page.keyboard.press('Enter'); await settle(); const s = await box('sql'), v = await page.locator('.canvas').boundingBox();
    ok('lo selecciona y lo centra', !await finder.isVisible() && await page.locator('[data-id="sql"].is-selected').count() === 1 && Math.abs(s.x + s.width / 2 - v.x - v.width / 2) < 4, JSON.stringify([s, v]));
    await find('linea limp'); await page.keyboard.press('Enter'); await settle();
    ok('ejecuta una acción sin escribir la tilde', await page.getByRole('button', { name: 'Líneas limpias' }).getAttribute('aria-pressed') === 'true');
    const nodes = await page.locator('.node').count(); await find('storage'); const kind = await page.locator('.finder-title').allInnerTexts();
    for (let i = 0; i < 10 && !(await option.innerText()).includes('Colocar'); i++) { await page.keyboard.press('ArrowDown'); await settle(); }
    await page.keyboard.press('Enter'); await settle(); await page.keyboard.press('Enter'); await settle();
    ok('coloca un servicio solo con el teclado', await page.locator('.node').count() === nodes + 1, kind.join());
    await find('exportar'); await page.keyboard.press('Enter'); await settle(); ok('una acción puede abrir otra ventana', await page.locator('.sheet[open] h2').first().innerText() === 'Exportar'); await page.keyboard.press('Escape'); await settle();
    await find('zzzz'); ok('dice que no hay resultados', (await finder.innerText()).includes('Nada coincide')); await page.keyboard.press('Escape'); await settle();
    await page.locator('.canvas').focus(); await page.keyboard.press('?'); await settle(); ok('? enseña los atajos', (await page.locator('.sheet[open]').innerText()).includes('Ctrl+K')); await page.screenshot({ path: shots + '-atajos.png' }); await page.keyboard.press('Escape'); await settle();
    const search = page.getByPlaceholder('Buscar servicio'); await search.click(); await page.keyboard.type('?'); await settle(); ok('al escribir, ? es solo un signo', await page.locator('dialog[open]').count() === 0 && await search.inputValue() === '?'); await search.fill('');
  }

  // Disponibilidad y caídas
  {
    const panel = page.getByRole('region', { name: 'Disponibilidad' }), outage = page.getByRole('region', { name: 'Simular una caída' }), flow = page.locator('.flow-row', { hasText: 'sql-web' });
    await bar('Nueva').click(); await settle(); await page.locator('.template', { hasText: 'Web zonal' }).click(); await settle(); await tab('Análisis'); await flow.waitFor();
    ok('techo teórico de cada flujo', /^99,9\d* %/.test(await flow.locator('.gap-sev').innerText()) && await page.locator('.flow-row').count() === 2, await panel.innerText());
    ok('advierte de que no es una previsión', (await panel.innerText()).includes('no una previsión'));
    await page.getByLabel('Objetivo (% del tiempo)').fill('99.999'); await page.keyboard.press('Tab'); await settle(); await flow.locator('summary').click();
    ok('compara con el objetivo', (await flow.innerText()).includes('No alcanza el objetivo') && await page.locator('.flow-row.is-fail').count() === 2, await flow.innerText());
    await page.screenshot({ path: shots + '-disponibilidad.png' });
    await page.getByLabel('Qué cae').selectOption('zone'); await settle(); ok('la redundancia de zona resiste', await outage.locator('.outcomes .is-pass').count() === 2, await outage.innerText());
    await page.getByLabel('Qué cae').selectOption('service:sql'); await settle();
    ok('si cae un servicio se corta su flujo', await outage.locator('.outcomes .is-fail').count() === 1 && await page.locator('.node.is-down[data-id="sql"]').count() === 1, await outage.innerText());
    await page.getByLabel('Qué cae').selectOption('region:spaincentral'); await settle(); ok('si cae la región se cortan todos', await outage.locator('.outcomes .is-fail').count() === 2, await outage.innerText());
    await outage.scrollIntoViewIfNeeded(); await page.screenshot({ path: shots + '-caida.png' });
    await page.getByRole('button', { name: 'Terminar la simulación' }).click(); await settle(); ok('al terminar se quitan las marcas', await page.locator('.is-down').count() === 0);

    // Coste. En la web se responde con precios fijos; en Windows, la app consulta la lista real.
    const cost = page.getByRole('region', { name: 'Coste mensual' }); let asked = 0, sent = '';
    if (!page.__name) await page.route('**/api/prices', route => {
      asked++; sent = route.request().postData();
      const p = (product, sku, meter, unit, amount) => ({ product, sku, meter, unit, from: 0, amount }), list = {
        'Azure App Service': [p('Azure App Service Premium v4 Plan - Linux', 'P1v4', 'P1v4', '1 Hour', 0.2)], 'NAT Gateway': [p('NAT Gateway', 'Standard', 'Standard Gateway', '1 Hour', 0.04), p('NAT Gateway', 'Standard', 'Standard Data Processed', '1 GB', 0.05)] };
      return route.fulfill({ json: JSON.parse(sent).map(query => ({ query, at: '2026-12-30T10:00:00Z', prices: list[query.service] || [] })) });
    });
    ok('no pide precios por su cuenta', asked === 0 && await cost.locator('.cost-total').count() === 0);
    await cost.getByRole('button', { name: 'Estimar coste' }).click(); await cost.locator('.cost-total').waitFor({ timeout: 60000 });
    const total = async () => Number((await cost.locator('.cost-total strong').innerText()).replace(/[^\d,]/g, '').replace(',', '.')), before = await total();
    ok('estima el coste', page.__name ? before > 300 : before === 467.2, await cost.innerText());
    if (!page.__name) ok('solo envía servicio, región y tamaño', !/web|sql-|10\.10/.test(sent) && sent.includes('spaincentral'), sent);
    const nat = cost.locator('[data-cost="nat"]'); await nat.locator('summary').click(); ok('lo que falta no suma', (await nat.innerText()).includes('indica la cantidad'), await nat.innerText());
    await nat.getByLabel('GB al mes').fill('1000'); await page.keyboard.press('Tab'); await settle(); ok('la cantidad entra en el total', await total() > before + 20, `${before} ${await total()}`);
    ok('no vuelve a preguntar', page.__name || asked === 1); ok('dice qué parte está incluida', /De \d+ elementos con coste/.test(await cost.innerText()) && (await cost.innerText()).includes('precio de lista'));
    await cost.scrollIntoViewIfNeeded(); await page.screenshot({ path: shots + '-coste.png' });
    if (!page.__name) await page.unroute('**/api/prices');
  }

  // Listas de roles y planes: se elige una opción o se escribe otra cosa
  {
    const c = await page.locator('.canvas').boundingBox(), list = page.locator('.combo-list'), option = t => list.getByRole('option', { name: t, exact: true });
    const field = name => page.locator('.side-body').getByRole('combobox', { name, exact: true }), open = name => page.locator('.side-body').getByRole('button', { name: 'Ver opciones de ' + name, exact: true }).click();
    await bar('Nueva').click(); await settle(); await place('App Service', c.x + 160, c.y + 300); await place('Virtual Machine', c.x + 620, c.y + 300);
    const [a, b] = await page.evaluate(() => [...document.querySelectorAll('.node[data-id]')].map(e => e.dataset.id)), to = await box(b);
    await clickNode(a); const port = await page.locator('.port').boundingBox(); await drag(port.x + 5, port.y + 5, to.x + to.width / 2, to.y + 30);
    await page.locator('.chooser button', { hasText: 'rol' }).first().click(); await settle(); await tab('Propiedades');
    await open('Rol'); await settle();
    ok('una VM ofrece roles propios y generales', await option('Virtual Machine Contributor').isVisible() && await option('Reader').count() === 1, await list.innerText().catch(() => 'sin lista'));
    await page.screenshot({ path: shots + '-roles.png' });
    await option('Virtual Machine Contributor').click(); await settle();
    ok('elegir un rol', await field('Rol').inputValue() === 'Virtual Machine Contributor' && await list.count() === 0, await field('Rol').inputValue());
    await open('Rol'); await settle(); ok('con un rol puesto se ven todos', await list.getByRole('option').count() > 5); await field('Rol').press('Escape');
    await field('Rol').fill('user acc'); await settle(); ok('filtra al escribir', await list.getByRole('option').count() === 1);
    await field('Rol').press('ArrowDown'); await field('Rol').press('Enter'); await settle(); await field('Rol').press('Tab'); await settle();
    ok('elegir con el teclado', await field('Rol').inputValue() === 'User Access Administrator', await field('Rol').inputValue());
    await field('Rol').fill('Mi rol propio'); await field('Rol').press('Tab'); await settle();
    ok('admite un rol escrito a mano', await field('Rol').inputValue() === 'Mi rol propio' && await list.count() === 0, await field('Rol').inputValue());
    await bar('Deshacer').click(); await settle(); ok('deshacer el rol', await field('Rol').inputValue() === 'User Access Administrator', await field('Rol').inputValue());
    await clickNode(a); await tab('Propiedades'); await open('Plan'); await option('P1v3').click(); await settle();
    ok('elegir un plan', await field('Plan').inputValue() === 'P1v3', await field('Plan').inputValue());
    await open('Plan'); await page.locator('.bar h1').click(); await settle(); ok('pulsar fuera cierra la lista', await list.count() === 0);
  }

  // Región: se elige por nombre, se hereda del grupo y se dice de dónde viene
  {
    const c = await page.locator('.canvas').boundingBox(), list = page.locator('.combo-list'), side = page.locator('.side-body');
    const field = name => side.getByRole('combobox', { name, exact: true }), hint = async name => (await side.locator('.field', { has: page.getByRole('combobox', { name, exact: true }) }).innerText());
    await bar('Nueva').click(); await settle(); await tab('Propiedades');
    await field('Región principal').fill('madrid'); await settle(); ok('una ciudad no es una región', await list.count() === 0);
    await field('Región principal').fill('españa'); await settle(); ok('la región se encuentra por país', await list.getByRole('option').count() === 1, await list.innerText().catch(() => 'sin lista'));
    await field('Región principal').press('ArrowDown'); await field('Región principal').press('Enter'); await settle(); await field('Región principal').press('Tab'); await settle();
    ok('y se elige con el teclado', await field('Región principal').inputValue() === 'spaincentral' && (await hint('Región principal')).includes('Spain Central, España'), await hint('Región principal'));
    await place('Resource group', c.x + 300, c.y + 200); const group = await page.evaluate(() => document.querySelector('[data-id]').dataset.id), g = await box(group);
    await place('Key Vault', g.x + g.width / 2, g.y + g.height / 2); const vault = await page.evaluate(x => [...document.querySelectorAll('.node[data-id]')].map(e => e.dataset.id).find(i => i !== x), group);
    await clickNode(vault); await tab('Propiedades'); ok('hereda la de la arquitectura', (await hint('Región')).includes('La de la arquitectura: Spain Central'), await hint('Región'));
    await page.mouse.click(g.x + 12, g.y + 12); await settle(); await field('Región').fill('Sweden Central'); await field('Región').press('Tab'); await settle();
    ok('el nombre se guarda como código', await field('Región').inputValue() === 'swedencentral', await field('Región').inputValue());
    await clickNode(vault); ok('y sus recursos la heredan', (await hint('Región')).includes('Heredada de') && (await hint('Región')).includes('Sweden Central'), await hint('Región'));
    await side.getByRole('button', { name: 'Ver opciones de Región', exact: true }).click(); await settle(); ok('primero las del diseño', /^En este diseño\s+spaincentral/.test(await list.innerText()), (await list.innerText()).slice(0, 80));
    await page.screenshot({ path: shots + '-region.png' }); await field('Región').press('Escape');
    await field('Región').fill('marte'); await field('Región').press('Tab'); await settle(); ok('una desconocida se admite con una nota', (await hint('Región')).includes('no está en la lista'), await hint('Región'));
  }

  // Modelos de Foundry: aviso si no están en la región y alternativas
  {
    const c = await page.locator('.canvas').boundingBox(), side = page.locator('.side-body'), hints = side.locator('.net-hints'), ids = () => page.evaluate(() => [...document.querySelectorAll('[data-id]')].map(e => e.dataset.id));
    const field = name => side.getByRole('combobox', { name, exact: true });
    await bar('Nueva').click(); await settle(); await tab('Propiedades'); await field('Región principal').fill('spaincentral'); await field('Región principal').press('Tab'); await settle();
    const before = await ids(); await place('Foundry', c.x + 300, c.y + 200); const account = (await ids()).find(i => !before.includes(i)), f = await box(account);
    await place('Despliegue de modelo', f.x + f.width / 2, f.y + f.height / 2); const model = (await ids()).find(i => !before.includes(i) && i !== account);
    await clickNode(model); await tab('Propiedades'); await side.getByLabel('Tipo de despliegue').selectOption('standard'); await settle();
    await side.getByRole('button', { name: 'Ver opciones de Modelo y versión', exact: true }).click(); await settle(); ok('ofrece primero los modelos de la región', (await page.locator('.combo-list').innerText()).includes('En Spain Central como Standard') || (await page.locator('.combo-list').innerText()).startsWith('En otra región'), (await page.locator('.combo-list').innerText()).slice(0, 80)); await field('Modelo y versión').press('Escape');
    await field('Modelo y versión').fill('gpt-5.1 2025-11-13'); await field('Modelo y versión').press('Tab'); await settle();
    ok('avisa de que el modelo no está en la región', (await hints.innerText()).includes('no figura en Spain Central como Standard'), await hints.innerText());
    ok('y dice dónde van los datos', (await hints.innerText()).includes('Lo que se guarda queda en España'));
    await page.screenshot({ path: shots + '-modelo.png' });
    await hints.getByRole('button', { name: 'Llevar a Sweden Central' }).click(); await settle(); await page.screenshot({ path: shots + '-modelo-propuesta.png' });
    await page.getByRole('button', { name: 'Aplicar propuesta' }).click(); await settle(); await clickNode(model); await tab('Propiedades');
    ok('la alternativa lo resuelve', !(await hints.innerText()).includes('no figura') && (await hints.innerText()).includes('queda en Suecia'), await hints.innerText());
    await bar('Deshacer').click(); await settle(); await clickNode(model); ok('y se puede deshacer', (await hints.innerText()).includes('no figura'), await hints.innerText());
  }

  // Foundry en otra región: la red de sus agentes, desde cero y con el asistente
  {
    const c = await page.locator('.canvas').boundingBox(), side = page.locator('.side-body'), ids = () => page.evaluate(() => [...document.querySelectorAll('[data-id]')].map(e => e.dataset.id));
    const add = async (name, x, y) => { const was = await ids(); await place(name, x, y); return (await ids()).find(i => !was.includes(i)); }, region = async v => { const f = side.getByRole('combobox', { name: 'Región', exact: true }); await f.fill(v); await f.press('Tab'); await settle(); };
    await bar('Nueva').click(); await settle(); await tab('Propiedades'); const main = side.getByRole('combobox', { name: 'Región principal', exact: true }); await main.fill('Spain Central'); await main.press('Tab'); await settle();
    const account = await add('Foundry', c.x + 220, c.y + 160), f = await box(account); await page.mouse.click(f.x + 12, f.y + 12); await settle(); await region('Sweden Central');
    const agent = await add('Agente de Foundry', f.x + f.width / 2, f.y + f.height / 2), search = await add('AI Search', c.x + c.width - 130, c.y + 200);
    await clickNode(search); await tab('Propiedades'); const level = side.getByRole('combobox', { name: 'Nivel', exact: true }); await level.fill('S1'); await level.press('Tab'); await settle();
    await clickNode(agent); const port = await page.locator('.port').boundingBox(), to = await box(search); await drag(port.x + 5, port.y + 5, to.x + to.width / 2, to.y + 30);
    await page.locator('.chooser button', { hasText: 'Tráfico' }).first().click(); await settle();
    await place('Virtual network', c.x + 200, c.y + c.height - 160); await clickNode(agent); await tab('Propiedades');
    const hint = page.locator('.net-hints'); ok('el agente dice que le falta una VNet en su región', (await hint.innerText()).includes('Sweden Central y ahí no hay ninguna VNet'), await hint.innerText());
    await tab('Red'); await page.getByRole('button', { name: 'Elegir paso a paso' }).click(); await settle(); const wizard = page.locator('.wizard');
    for (let i = 0; i < 2; i++) { await wizard.getByRole('button', { name: 'Siguiente' }).press('Enter'); await settle(); }
    ok('el asistente avisa de la VNet de más y de su coste', (await wizard.innerText()).includes('otra VNet en Sweden Central') && (await wizard.innerText()).includes('se cobra'), await wizard.innerText());
    await page.screenshot({ path: shots + '-regiones-asistente.png' });
    for (let i = 0; i < 2; i++) { await wizard.getByRole('button', { name: 'Siguiente' }).press('Enter'); await settle(); }
    await wizard.getByRole('button', { name: 'Ver la propuesta' }).press('Enter'); await settle(); await page.waitForTimeout(400); await page.screenshot({ path: shots + '-regiones-propuesta.png' });
    ok('la propuesta explica por qué', (await side.innerText()).includes('vnet-swedencentral hace falta porque los agentes'), (await side.innerText()).slice(0, 400));
    await page.getByRole('button', { name: 'Aplicar propuesta' }).click(); await settle(); await clickNode(agent); await tab('Propiedades');
    ok('y el agente queda en red', !(await side.innerText()).includes('no hay ninguna VNet'), await side.innerText()); await page.screenshot({ path: shots + '-regiones.png' });
    await bar('Nueva').click(); await settle(); await page.locator('.template', { hasText: 'Foundry en otra región' }).click(); await settle(); ok('la plantilla de dos regiones es apta', await chip() === 'Apta', await chip()); await page.screenshot({ path: shots + '-regiones-plantilla.png' });
    await tab('Red'); await settle(); ok('Red explica lo que cruza de región', (await side.locator('.net-cross').innerText()).includes('Azure lo permite sin peering'), await side.innerText()); await side.locator('.net-cross').scrollIntoViewIfNeeded(); await page.screenshot({ path: shots + '-regiones-red.png' });
  }

  // Actualizar datos de Azure, con respuestas simuladas (en Windows no hay peticiones que interceptar)
  {
    const open = page.locator('.sheet[open]'), button = page.getByRole('button', { name: 'Actualizar datos de Azure' });
    await bar('Nueva').click(); await settle(); await place('Virtual Machine', X, Y); await button.click(); await open.waitFor();
    ok('explica qué se actualiza', (await open.innerText()).includes('Usas los datos que trae la app') && (await open.innerText()).includes('no tiene región principal'), await open.innerText());
    if (!page.__name) {
      const id = '11111111-2222-3333-4444-555555555555', svg = '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 18 18"><rect width="18" height="18" fill="#ff00aa"/></svg>';
      const data = { roles: { 'Rol de prueba': id }, serviceRoles: { vm: ['Rol de prueba'] }, plans: { 'vm.sku': Array.from({ length: 1200 }, (_, i) => 'Standard_X' + i + '_v9') }, icons: { vm: svg }, region: 'spaincentral', at: new Date().toISOString(), base: 'x' };
      const reply = (url, body) => page.route(url, r => r.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) }));
      await reply('**/api/catalog/check*', { id: 'a', changes: [{ kind: 'Added', group: 'Roles', text: 'Rol de prueba (Virtual Machine)' }, { kind: 'Changed', group: 'Iconos', text: 'Virtual Machine' }], problems: ['No se han podido descargar los planes. Comprueba la conexión.'] });
      await reply('**/api/catalog/apply*', data);
      const icon = () => page.locator('.node image').first().getAttribute('href');
      await open.getByRole('button', { name: 'Buscar cambios' }).click(); await settle();
      ok('enseña los cambios antes de aplicarlos', (await open.innerText()).includes('Rol de prueba') && (await open.innerText()).includes('No se han podido descargar los planes') && !(await icon()).startsWith('data:'), await open.innerText());
      await page.screenshot({ path: shots + '-actualizar.png' });
      await open.getByRole('button', { name: 'Aplicar', exact: true }).click(); await settle();
      ok('aplica el icono nuevo', (await icon()).startsWith('data:image/svg') && (await open.innerText()).includes('Datos actualizados.'), await icon());
      await open.getByRole('button', { name: 'Cerrar' }).click(); await settle();
      await clickNode(await page.locator('.node[data-id]').first().getAttribute('data-id')); await tab('Propiedades');
      await page.locator('.side-body').getByRole('button', { name: 'Ver opciones de Tamaño', exact: true }).click(); await settle(); const list = page.locator('.combo-list');
      ok('la lista larga se recorta y lo dice', await list.getByRole('option').count() === 150 && (await list.innerText()).includes('Escribe para encontrarlas'), String(await list.getByRole('option').count()));
      const size = page.locator('.side-body').getByRole('combobox', { name: 'Tamaño', exact: true }); await size.fill('X1177_'); await settle(); ok('y se encuentra escribiendo', await list.getByRole('option').count() === 1); await size.press('Escape');
      const drawn = await png(false, '.playwright-mcp/icono-actualizado.png'); ok('la imagen exportada lleva el icono nuevo', drawn.pink > 100, JSON.stringify(drawn));
      await button.click(); await settle(); await open.getByRole('button', { name: 'Volver a los de la app' }).click(); await settle();
      ok('vuelve a los datos de la app', !(await icon()).startsWith('data:') && (await open.innerText()).includes('Usas los datos que trae la app'), await icon());
      await page.unroute('**/api/catalog/check*'); await page.unroute('**/api/catalog/apply*');
    }
    await open.getByRole('button', { name: 'Cerrar' }).click(); await settle();
  }

  // Editor de reglas: se eligen elementos del diagrama en vez de escribir la línea
  {
    await bar('Nueva').click(); await settle(); await page.locator('.template', { hasText: 'Web zonal' }).click(); await settle();
    const rules = page.locator('.rules-edit'), rows = rules.locator('.rule-row'), field = n => rules.getByRole('combobox', { name: n, exact: true }), said = async () => (await rules.innerText()).replace(/\s+/g, ' ');
    const choose = async (label, option) => { await rules.getByRole('button', { name: 'Ver opciones de ' + label, exact: true }).click(); await settle(); await page.locator('.combo-list').getByRole('option', { name: option, exact: true }).click(); await settle(); };
    const act = async (row, name) => { await row.getByRole('button', { name, exact: true }).click(); await settle(); };
    await clickNode('nsg-pe'); await tab('Propiedades');
    ok('las reglas se leen como frases', (await said()).includes('Denegar Cualquier puerto Cualquiera → Cualquiera') && await rows.count() === 2, await said());
    await rules.getByRole('button', { name: 'Añadir regla' }).click(); await settle();
    ok('propone el puerto de lo que hay detrás o lo deja en blanco', await field('Hasta').inputValue() === 'Cualquiera', await field('Hasta').inputValue());
    ok('una regla nueva permite la entrada', await rules.getByLabel('Acción').inputValue() === 'Allow' && await rules.getByLabel('Sentido').inputValue() === 'In');
    await choose('Desde', 'snet-integracion'); await choose('Hasta', 'pe-sql');
    ok('al elegir destino propone su puerto', await field('Servicio o puertos').inputValue() === 'SQL Server (1433)', await field('Servicio o puertos').inputValue());
    await page.screenshot({ path: shots + '-regla-nueva.png' });
    await rules.getByRole('button', { name: 'Añadir', exact: true }).click(); await settle();
    ok('la regla nueva queda antes de la que cierra', await rows.count() === 3 && (await rows.nth(1).innerText()).includes('snet-integracion → pe-sql') && await chip() === 'Apta', await said());
    await act(rows.nth(1), 'Subir la regla'); ok('subir una regla', (await rows.nth(0).innerText()).includes('pe-sql'), await said());
    await act(rows.nth(2), 'Subir la regla'); ok('avisa de una regla que no actúa nunca', (await said()).includes('No actúa nunca'), await said());
    await act(rows.nth(1), 'Bajar la regla'); ok('bajarla quita el aviso', !(await said()).includes('No actúa nunca'), await said());
    await act(rows.nth(0), 'Editar'); await field('Desde').fill('no existe-'); await field('Desde').press('Tab'); await rules.getByRole('button', { name: 'Guardar', exact: true }).click(); await settle();
    ok('un origen que no se entiende se explica', (await rules.getByRole('alert').innerText()).includes('No se entiende el origen') && await field('Desde').inputValue() === 'no existe-', await said());
    await field('Desde').fill('10.10.1.0/26'); await field('Servicio o puertos').fill('443, 1433'); await field('Servicio o puertos').press('Tab'); await rules.getByRole('button', { name: 'Guardar', exact: true }).click(); await settle();
    await act(rows.nth(1), 'Editar'); await rules.getByLabel('Acción').selectOption('Denegar'); await rules.getByLabel('Sentido').selectOption('Salida'); await rules.getByRole('button', { name: 'Guardar', exact: true }).click(); await settle();
    ok('cambiar la acción y el sentido', (await rows.nth(2).innerText()).startsWith('Denegar 443, 1433') && !(await said()).includes('puede salir a cualquier sitio'), await said()); await bar('Deshacer').click(); await settle();
    ok('admite un rango y puertos escritos', (await rows.nth(0).innerText()).includes('443, 1433'), await said());
    await rules.getByRole('button', { name: 'Ver como texto' }).click(); await settle(); const text = rules.locator('textarea');
    ok('el texto guarda identificadores', /^\d+ Allow Inbound Tcp 10\.10\.1\.0\/26 pe-sql 443,1433$/m.test(await text.inputValue()), await text.inputValue());
    await text.fill(await text.inputValue() + '\nesto no vale'); await text.press('Tab'); await settle(); await rules.getByRole('button', { name: 'Volver a la lista' }).click(); await settle();
    ok('una línea mala se ve y se puede quitar', (await said()).includes('No se entienden') && await chip() === 'No apta', await said());
    await page.screenshot({ path: shots + '-reglas.png' });
    await act(rules.locator('.is-bad'), 'Quitar'); ok('quitarla lo arregla', await chip() === 'Apta' && await rules.locator('.is-bad').count() === 0, await chip());
    await bar('Deshacer').click(); await settle(); ok('deshacer la devuelve', await rules.locator('.is-bad').count() === 1); await bar('Rehacer').click(); await settle();

    // Solo con el teclado
    await rules.getByRole('button', { name: 'Añadir regla' }).focus(); await page.keyboard.press('Enter'); await settle();
    ok('el foco entra en el formulario', await page.evaluate(() => document.activeElement?.tagName === 'SELECT'));
    await page.keyboard.press('Tab'); await page.keyboard.press('Tab'); await page.keyboard.type('Internet'); await page.keyboard.press('Tab'); await page.keyboard.press('Tab'); await page.keyboard.type('SSH'); await page.keyboard.press('Tab'); await page.keyboard.press('Tab'); await page.keyboard.press('Enter'); await settle();
    ok('añadir una regla sin ratón, y avisa de Internet', (await said()).includes('Deja entrar desde todo Internet') && await chip() === 'No apta', await said());

    await rules.getByRole('button', { name: 'Añadir regla' }).click(); await settle(); const lost = [];
    for (let i = 0; i < 12; i++) { const t = 'red-de-prueba-' + i + '.example.com'; await field('Desde').press('Control+A'); await page.keyboard.type(t); await page.waitForTimeout(150); const v = await field('Desde').inputValue(); if (v !== t) lost.push(v); }
    ok('escribir deprisa no pierde letras', lost.length === 0, lost.join(' ')); await rules.getByRole('button', { name: 'Cancelar', exact: true }).click(); await settle();

    // Firewall y rutas
    await bar('Nueva').click(); await settle(); await page.locator('.template', { hasText: 'Hub' }).first().click(); await settle();
    const of = s => page.evaluate(x => [...document.querySelectorAll('.node[data-id]')].find(e => e.textContent.includes(x))?.dataset.id, s);
    await clickNode(await of('afw-hub')); await tab('Propiedades'); await rules.getByRole('button', { name: 'Añadir regla' }).click(); await settle();
    await choose('Desde', 'Cualquiera'); await field('Hasta').fill('*.contoso.com'); await field('Hasta').press('Tab'); await choose('Servicio o puertos', 'HTTPS (443)');
    ok('un destino por nombre pide una regla de aplicación', await rules.getByLabel('Protocolo').inputValue() === 'Https', await rules.getByLabel('Protocolo').inputValue());
    await rules.getByRole('button', { name: 'Añadir', exact: true }).click(); await settle(); ok('regla de firewall por nombre', (await said()).includes('Cualquiera → *.contoso.com'), await said());
    await clickNode(await of('rt-gateway')); await tab('Propiedades'); await rules.getByRole('button', { name: 'Añadir ruta' }).click(); await settle();
    await choose('El tráfico hacia', 'Todo lo demás (0.0.0.0/0)'); await rules.getByRole('button', { name: 'Ver opciones de Va por', exact: true }).click(); await settle(); await page.locator('.combo-list').getByRole('option', { name: /^afw-hub/ }).click(); await settle();
    await rules.getByRole('button', { name: 'Añadir', exact: true }).click(); await settle(); ok('una ruta hacia el firewall sin saber su IP', /Todo lo demás \(0\.0\.0\.0\/0\) va por afw-hub \(10\./.test(await said()), await said());
    await page.screenshot({ path: shots + '-rutas.png' });
  }

  // Reglas a partir de lo dibujado
  {
    await bar('Nueva').click(); await settle(); await page.locator('.template', { hasText: 'Web zonal' }).click(); await settle();
    const rules = page.locator('.rules-edit'), card = page.locator('.proposal:visible'), said = async l => (await l.innerText()).replace(/\s+/g, ' ');
    const write = async t => { await rules.getByRole('button', { name: 'Ver como texto' }).click(); await settle(); await rules.locator('textarea').fill(t); await rules.locator('textarea').press('Tab'); await settle(); await rules.getByRole('button', { name: 'Volver a la lista' }).click(); await settle(); };
    const create = async () => { await rules.getByRole('button', { name: 'Crear reglas según las conexiones' }).click(); await settle(); };
    await clickNode('nsg-pe'); await tab('Propiedades'); await create();
    ok('si no falta ninguna regla, lo dice', (await said(rules)).includes('ya permiten todo lo dibujado') && await card.count() === 0, await said(rules));
    await write('4000 Deny Inbound * * * *'); ok('cerrarlo todo corta lo dibujado', !(await said(rules)).includes('Permitir'), await said(rules));
    await create();
    ok('propone lo que falta, con nombres', /Nueva: permitir 443, 1433, snet-integracion → snet-endpoints \(entrada\)/.test(await said(card)) && !(await said(card)).includes('Allow Inbound'), await said(card));
    await page.screenshot({ path: shots + '-reglas-propuestas.png' });
    await card.getByRole('button', { name: 'Descartar' }).click(); await settle(); ok('descartar vuelve al NSG sin cambios', await card.count() === 0 && !(await said(rules)).includes('Permitir'), await said(rules));
    await create(); await card.getByRole('button', { name: 'Aplicar propuesta' }).click(); await settle();
    ok('aplicarla deja el NSG a la vista y el diseño apto', (await said(rules)).includes('snet-integracion → snet-endpoints') && await chip() === 'Apta', await said(rules));
    await bar('Deshacer').click(); await settle(); ok('un solo deshacer la quita', !(await said(rules)).includes('Permitir'), await said(rules));

    await bar('Trazar tráfico').click(); await settle();
    const trace = page.locator('.trace');
    await trace.locator('select').nth(0).selectOption({ label: 'app-web' }); await trace.locator('select').nth(1).selectOption({ label: 'sql-web' }); await settle();
    ok('la traza dice qué lo corta', (await said(trace)).includes('El paquete no llega'), await said(trace));
    await page.screenshot({ path: shots + '-permitir.png' });
    await trace.getByRole('button', { name: 'Permitir este tráfico' }).click(); await settle();
    ok('permitirlo desde la traza se ve antes', (await said(card)).includes('SQL Server (1433), snet-integracion → snet-endpoints'), await said(card));
    await card.getByRole('button', { name: 'Aplicar propuesta' }).click(); await settle();
    ok('y el paquete llega', (await said(trace)).includes('El paquete llega') && await trace.getByRole('button', { name: 'Permitir este tráfico' }).count() === 0, await said(trace));
    await trace.getByRole('button', { name: 'Cerrar traza' }).click(); await settle();
  }

  // Pistas al conectar
  {
    await bar('Nueva').click(); await settle();
    const v = await page.locator('.canvas').boundingBox(), vx = v.x + 260, vy = v.y + 240;
    await place('Virtual network', vx, vy); await place('Subnet', vx, vy + 10); await place('Private endpoint', vx, vy + 20); await place('App Service', v.x + 640, v.y + 160);
    const count = () => page.locator('.node[data-id]').count(), idOf = p => page.evaluate(p => [...document.querySelectorAll('[data-id]')].find(e => e.dataset.id.startsWith(p))?.dataset.id, p);
    const names = (text, zone) => text.split(/[\s,;:()]+/).some(w => w.replace(/\.$/, '') === zone);
    const note = page.locator('.canvas-note'), hints = page.locator('.net-hints'), app = await idOf('appservice'), pe = await idOf('privateendpoint');
    const joinTo = async (a, b) => { await clickNode(a); const p = await page.locator('.port').boundingBox(), t = await box(b); await drag(p.x + p.width / 2, p.y + p.height / 2, t.x + t.width / 2, t.y + 30); };
    await page.locator(`[data-id="${await idOf('vnet')}"]`).first().waitFor(); const seen = await page.locator('.canvas').innerHTML();
    ok('la VNet y la subnet nacen con rango', seen.includes('10.0.0.0/16') && seen.includes('10.0.0.0/24'));
    await clickNode(pe); await tab('Propiedades'); ok('el endpoint suelto dice qué le falta', (await hints.innerText()).includes('Conéctalo con el servicio'), await hints.innerText());
    const n0 = await count(); await joinTo(app, pe);
    const options = await page.locator('.chooser').innerText(); ok('pregunta con palabras', options.includes('da entrada privada a') && options.includes('llama a través de'), options);
    await page.screenshot({ path: shots + '-elegir-conexion.png' });
    await page.locator('.chooser button').first().click(); await settle();
    ok('conectar el servicio con el endpoint crea su DNS y lo cuenta', await count() === n0 + 1 && names(await note.innerText(), 'privatelink.azurewebsites.net'), await count() + ' ' + await note.allInnerTexts());
    await page.screenshot({ path: shots + '-dns-creado.png' });
    await note.getByRole('button', { name: 'Deshacer' }).click(); await settle();
    ok('un solo deshacer lo quita todo', await count() === n0 && await page.locator('.link').count() === 0 && await note.count() === 0, String(await count()));

    await place('Azure SQL', v.x + 640, v.y + 330); await joinTo(app, await idOf('sql'));
    if (await page.locator('.chooser').count()) { await page.locator('.chooser button', { hasText: 'Tráfico' }).first().click(); await settle(); }
    await hints.getByRole('button', { name: 'Hacerlo privado' }).click(); await settle();
    ok('una llamada pública se puede hacer privada', names(await page.locator('.proposal:visible').innerText(), 'privatelink.database.windows.net'), await page.locator('.proposal:visible').allInnerTexts() + '');
    await page.screenshot({ path: shots + '-hacer-privado.png' });
    await page.locator('.proposal:visible').getByRole('button', { name: 'Aplicar propuesta' }).click(); await settle();
    ok('después explica el paso siguiente', (await hints.innerText()).includes('aún no llega al private endpoint'), await hints.allInnerTexts() + '');
  }

  // Preparar la red
  {
    await bar('Nueva').click(); await settle();
    const v = await page.locator('.canvas').boundingBox(), card = page.locator('.proposal:visible'), wizard = page.locator('.wizard'), panel = page.locator('.side-body');
    const idOf = p => page.evaluate(p => [...document.querySelectorAll('[data-id]')].find(e => e.dataset.id.startsWith(p))?.dataset.id, p), count = () => page.locator('.node[data-id]').count();
    const said = async l => (await l.innerText()).replace(/\s+/g, ' '), press = async (l, n) => { await l.getByRole('button', { name: n, exact: true }).click(); await settle(); };
    await place('App Service', v.x + 200, v.y + 200); await place('Azure SQL', v.x + 480, v.y + 200); await place('Key Vault', v.x + 480, v.y + 380);
    const app = await idOf('appservice');
    for (const to of [await idOf('sql'), await idOf('keyvault')]) {
      await clickNode(app); const p = await page.locator('.port').boundingBox(), t = await box(to); await drag(p.x + p.width / 2, p.y + p.height / 2, t.x + t.width / 2, t.y + 30);
      if (await page.locator('.chooser').count()) { await page.locator('.chooser button', { hasText: 'Tráfico' }).first().click(); await settle(); }
    }
    await clickNode(app); await tab('Propiedades'); const plan = panel.getByLabel('SKU').or(panel.getByLabel('Plan')).first(); await plan.fill('P1V3'); await plan.press('Tab'); await settle();
    await tab('Red'); const n0 = await count(); await press(panel, 'Preparar la red'); await card.waitFor(); ok('una lista larga sale plegada, con el botón a la vista', !await card.locator('.diff').first().isVisible() && (await card.getByRole('button', { name: 'Aplicar propuesta' }).boundingBox()).y < 860, await said(card)); await card.locator('.all-changes summary').click(); await settle();
    ok('preparar la red propone todas las piezas', /vnet-principal.*NAT Gateway.*pe-sql.*privatelink.database.windows.net.*pe-keyvault/.test(await said(card)) && (await said(card)).includes('Mantienen su acceso público'), await said(card));
    await page.screenshot({ path: shots + '-red-preparada.png' });
    await press(card, 'Aplicar propuesta'); ok('se aplica de una vez', await count() === n0 + 7 && (await page.locator('.canvas').innerHTML()).includes('snet-private-endpoints'), String(await count()));
    await press(panel, 'Preparar la red'); ok('repetirlo no añade nada', await card.count() === 0 && (await said(panel)).includes('No hay nada más que preparar'), await said(panel));
    await bar('Deshacer').click(); await settle(); ok('un solo deshacer la quita', await count() === n0, String(await count()));

    // El asistente, solo con el teclado
    await page.keyboard.press('Control+k'); await page.locator('.finder').waitFor(); await page.keyboard.type('Preparar la red'); await settle(); await page.keyboard.press('Enter'); await settle();
    ok('Ctrl+K abre el asistente en la primera pregunta', (await said(wizard)).includes('¿Qué se usa desde Internet?') && await page.evaluate(() => document.activeElement?.id) === 'wizard-title', await said(wizard));
    await page.screenshot({ path: shots + '-asistente-1.png' });
    const next = async () => { await wizard.getByRole('button', { name: 'Siguiente' }).focus(); await page.keyboard.press('Enter'); await settle(); };
    ok('la web queda marcada como pública', await wizard.getByLabel(app).isChecked()); await next();
    ok('los datos quedan marcados como privados', await wizard.locator('input:checked').count() === 2, await said(wizard)); await next();
    await wizard.getByLabel('Una VNet central').focus(); await page.keyboard.press('Space'); await settle(); await next();
    await wizard.getByLabel('Azure Firewall').focus(); await page.keyboard.press('Space'); await settle(); await page.screenshot({ path: shots + '-asistente-4.png' }); await next();
    await wizard.getByLabel('Rango').focus(); await page.keyboard.type('8.8.0.0/16'); await settle();
    ok('un rango público no se admite', (await said(wizard)).includes('Usa un rango privado') && await wizard.getByRole('button', { name: 'Ver la propuesta' }).isDisabled(), await said(wizard));
    await page.keyboard.press('Control+A'); await page.keyboard.type('10.40.0.0/16'); await settle();
    await wizard.getByRole('button', { name: 'Ver la propuesta' }).focus(); await page.keyboard.press('Enter'); await card.waitFor(); await settle(); await page.screenshot({ path: shots + '-asistente-propuesta.png' }); await card.locator('.all-changes summary').click(); await settle();
    ok('respeta lo elegido', (await said(card)).includes('vnet-hub') && (await said(card)).includes('Azure Firewall') && !(await said(card)).includes('NAT Gateway') && (await page.locator('.canvas').innerHTML()).includes('10.40.0.0/16'), await said(card));
    await press(card, 'Descartar'); ok('descartar no cambia nada', await count() === n0, String(await count()));
  }

  // Comparar versiones
  {
    const panel = page.locator('.compare'), mark = id => page.locator(`[data-id="${id}"]`).getAttribute('class').catch(() => '');
    await bar('Nueva').click(); await settle(); await page.locator('.template', { hasText: 'Web zonal' }).click(); await settle(); await bar('Guardar').click(); await settle();
    await clickNode('sql'); await tab('Propiedades'); await page.getByLabel('Acceso público', { exact: true }).selectOption('enabled'); await settle();
    const u = await box('users'); await drag(u.x + u.width / 2, u.y + 20, u.x + u.width / 2, u.y + 90);
    await clickNode('kv'); await page.locator('.canvas').press('Delete'); await settle();
    await bar('Comparar').click(); await page.locator('.sheet[open]').getByRole('button', { name: 'Lo último que guardaste' }).click(); await panel.waitFor();
    const said = await panel.innerText();
    ok('compara con lo guardado', said.includes('De «Apta» a «No apta»') && said.includes('Acceso público: disabled → enabled') && said.includes('Se quita kv-web'), said);
    ok('mover un icono no cuenta como cambio', said.includes('Solo en el dibujo') && !said.includes('Cambia Usuarios'), said);
    ok('el lienzo marca lo cambiado y lo quitado', (await mark('sql')).includes('is-changed') && (await mark('kv')).includes('is-removed'));
    await page.screenshot({ path: shots + '-comparar.png' });
    await page.locator('.canvas').press('Control+z'); await settle(); ok('comparar es de solo lectura', await panel.innerText() === said && await bar('Exportar').isDisabled());
    await panel.locator('li', { hasText: 'Se quita kv-web' }).getByRole('button', { name: 'Ver' }).click(); await settle(); ok('señala el cambio en el lienzo', (await mark('kv')).includes('is-selected'));
    await panel.getByRole('button', { name: 'Invertir' }).click(); await settle();
    ok('invertir la comparación', (await panel.innerText()).includes('Se añade kv-web') && (await mark('kv')).includes('is-added'));
    await panel.getByRole('button', { name: 'Cerrar comparación' }).click(); await settle();
    ok('al cerrarla vuelve el diseño', await page.locator('[data-id="kv"]').count() === 0 && await page.locator('.is-changed, .is-removed, .is-added').count() === 0 && await chip() === 'No apta');
    const file = text => page.locator('.sheet[open]').getByLabel('Archivo con el que comparar').setInputFiles({ name: 'otro.json', mimeType: 'application/json', buffer: Buffer.from(text) });
    await bar('Comparar').click(); await settle(); await file('{ roto'); await settle();
    ok('un archivo roto se explica', (await page.locator('.sheet[open] .error').innerText()).includes('no es una arquitectura válida'));
    await file(JSON.stringify({ name: 'Otro', nodes: [{ id: 'x', service: 'vm', name: 'suelta', x: 0, y: 0, w: 104, h: 84 }] })); await panel.waitFor();
    ok('avisa si no son versiones del mismo diseño', (await panel.innerText()).includes('No comparten ningún elemento') && (await panel.innerText()).includes('De «otro.json»'));
    await panel.getByRole('button', { name: 'Cerrar comparación' }).click(); await settle(); await bar('Guardar').click(); await settle();
  }

  // Decisiones y documento de diseño
  {
    const rows = page.locator('.decision'), first = rows.first();
    await bar('Nueva').click(); await settle(); await page.locator('.template', { hasText: 'Web zonal' }).click(); await settle();
    await clickNode('sql'); await tab('Propiedades'); await page.getByRole('button', { name: 'Nueva decisión' }).click(); await settle();
    await first.getByLabel('Título').fill('SQL en lugar de Cosmos DB'); await first.getByLabel('Título').press('Tab'); await settle();
    await first.getByLabel('Estado').selectOption('Accepted'); await first.getByLabel('Contexto').fill('Datos relacionales.\nTransacciones.'); await first.getByLabel('Contexto').press('Tab'); await settle();
    ok('la decisión nace abierta y ligada al elemento', (await first.innerText()).includes('sql-web') && await first.getByLabel('Contexto').isVisible() && (await first.locator('summary').innerText()).includes('Aceptada'), await first.innerText());
    await page.screenshot({ path: shots + '-decision.png' });
    await clickNode('app'); ok('otro elemento no la muestra', await rows.count() === 0);
    await page.locator('.canvas').press('Escape'); await page.mouse.click(760, 730); await settle();
    ok('en la arquitectura están todas', await rows.count() === 1);
    const save = async name => {
      await bar('Exportar').click(); await settle(); const file = page.waitForEvent('download', { timeout: 15000 }).catch(() => null);
      await page.locator('.sheet[open]').getByRole('button', { name }).click(); const d = await file; await settle(); return d;
    };
    const page_ = await save('Descargar documento HTML');
    ok('descarga el documento HTML', !!page_?.suggestedFilename().endsWith('-diseno.html') && (await page.locator('.toast').innerText()).includes('Documento de diseño descargado'), await page.locator('.toast').innerText());
    if (page_ && !page.__name) {
      await page_.saveAs(shots + '-diseno.html');
      let html = ''; for await (const c of await page_.createReadStream()) html += c.toString('utf8');
      const shown = await page.evaluate(async h => {
        const d = new DOMParser().parseFromString(h, 'text/html'), i = new Image(); i.src = d.querySelector('img')?.src ?? ''; await i.decode().catch(() => {});
        return { width: i.naturalWidth, titles: d.querySelectorAll('h2').length, text: d.body.textContent };
      }, html);
      ok('el documento lleva diagrama, secciones y decisión', shown.width > 500 && shown.titles === 12 && shown.text.includes('SQL en lugar de Cosmos DB') && shown.text.includes('snet-endpoints'), JSON.stringify({ ...shown, text: '' }));
    }
    ok('descarga el documento en Markdown', !!(await save('En Markdown (ZIP)'))?.suggestedFilename().endsWith('-diseno.zip'));
    await first.locator('summary').click(); await settle(); await first.getByRole('button', { name: 'Eliminar decisión' }).click(); await settle();
    ok('eliminar una decisión', await rows.count() === 0);
  }

  // Requisitos de tráfico
  {
    const reqs = page.locator('[data-requirement]'), first = reqs.first();
    await bar('Nueva').click(); await settle(); await page.locator('.template', { hasText: 'Web zonal' }).click(); await settle(); await tab('Red');
    await page.getByRole('button', { name: 'Exigirlo' }).click(); await settle();
    ok('aislar los datos de Internet se cumple', await reqs.count() === 1 && (await first.innerText()).includes('Cumple') && await chip() === 'Apta', await chip());
    ok('la sugerencia desaparece', await page.getByRole('button', { name: 'Exigirlo' }).count() === 0);
    const sql = await page.evaluate(() => [...document.querySelectorAll('.node')].find(e => e.textContent.includes('sql') && !/pe-|dns/.test(e.textContent))?.dataset.id);
    await clickNode(sql); await tab('Propiedades'); await page.getByLabel('Acceso público', { exact: true }).selectOption('enabled'); await settle(); await tab('Red');
    ok('abrir la base de datos incumple el requisito', (await first.innerText()).includes('Falla') && await chip() === 'No apta', await first.innerText());
    await first.locator('summary').click(); await first.getByRole('button', { name: 'Ver traza' }).click(); await settle();
    ok('su traza enseña que llega', await page.locator('.trace-result').innerText() === 'El paquete llega.' && (await page.locator('.trace-require').innerText()).includes('no debe llegar') && await page.locator('.trace-result.blocked').count() === 1, await page.locator('.trace').innerText());
    await page.screenshot({ path: shots + '-requisitos.png' });
    await bar('Deshacer').click(); await settle();
    ok('al deshacer se vuelve a cumplir', (await first.innerText()).includes('Cumple') && await page.locator('.trace-result').innerText() === 'El paquete no llega.', await first.innerText());
    const app = await page.evaluate(() => [...document.querySelector('#rq-to').options].find(o => /^app/.test(o.textContent))?.value);
    const net = await page.evaluate(() => [...document.querySelector('#rq-from').options].find(o => o.textContent === 'Usuarios')?.value);
    await page.locator('.add-requirement > summary').click(); await page.locator('#rq-from').selectOption(net); await page.locator('#rq-to').selectOption(app);
    await page.locator('.add-requirement').getByRole('button', { name: 'Añadir' }).click(); await settle();
    ok('llegar por Front Door también cuenta', await reqs.count() === 2 && (await reqs.nth(1).innerText()).includes('Falla'), await reqs.last().innerText());
    await page.screenshot({ path: shots + '-requisitos-panel.png' });
    await reqs.nth(1).locator('summary').click(); await reqs.nth(1).getByRole('button', { name: 'Quitar requisito' }).click(); await settle();
    ok('quitar un requisito', await reqs.count() === 1 && await chip() === 'Apta', await chip());
    await page.locator('.trace-form select').first().selectOption(net); await page.locator('.trace-form select').nth(1).selectOption(app); await settle();
    await page.getByRole('button', { name: 'Exigir que llegue' }).click(); await settle();
    ok('exigir desde una traza', await reqs.count() === 2 && (await reqs.nth(1).innerText()).includes('Debe llegar') && (await page.locator('.trace-require').innerText()).includes('debe llegar'), await reqs.last().innerText());
    await page.getByRole('button', { name: 'Cerrar traza' }).click(); await settle();
  }

  // No perder trabajo: borrador, recuperación y Ctrl+S
  {
    const state = () => page.locator('.save-state').innerText(), title = () => page.locator('.bar h1').innerText();
    const asks = () => page.evaluate(() => !dispatchEvent(new Event('beforeunload', { cancelable: true })));
    const written = () => page.waitForTimeout(3200), name = page.locator('#an');
    const reopen = async () => {
      // Un cierre inesperado no pregunta.
      await page.evaluate(async () => (await import(new URL('_content/ArchSimulator.Shared/arch.js', document.baseURI).href)).guardClose(false));
      await page.reload(); await page.getByPlaceholder('Buscar servicio').waitFor({ timeout: 40000 }); await page.waitForTimeout(1200);
      await page.evaluate(() => { window.confirm = () => true; });
    };
    const pending = n => page.locator('dialog[open] li', { hasText: n });
    const mine = `Borrador ${page.__name || 'web'} ${Date.now()}`;
    await bar('Nueva').click(); await settle(); await page.locator('.template', { hasText: 'Web zonal' }).click(); await settle();
    ok('una plantilla sin tocar no pregunta al cerrar', !await asks() && await state() === 'Sin guardar', await state());
    await tab('Propiedades'); await name.fill(mine); await page.keyboard.press('Control+s'); await settle();
    ok('Ctrl+S guarda también lo que estás escribiendo', await state() === 'Guardado' && await title() === mine, `${await state()} ${await title()}`);
    await name.fill(mine + ' cambiado'); await name.press('Tab'); await settle();
    ok('con cambios pregunta al cerrar', await asks() && await state() === 'Sin guardar', await state());
    await written(); await reopen();
    ok('al reabrir ofrece los cambios', await pending(mine + ' cambiado').count() === 1);
    await page.screenshot({ path: shots + '-recuperar.png' });
    await pending(mine + ' cambiado').getByRole('button', { name: 'Recuperar' }).click(); await settle();
    ok('recupera los cambios sin guardarlos', await title() === mine + ' cambiado' && await state() === 'Sin guardar' && await page.locator('.node').count() > 5, `${await title()} ${await state()}`);
    await bar('Abrir').click(); await settle();
    ok('el proyecto guardado sigue igual', await page.locator('dialog[open] .linkish', { hasText: new RegExp(`^${mine}$`) }).count() > 0);
    await page.locator('dialog[open]').getByRole('button', { name: 'Cerrar' }).click(); await settle();
    await page.keyboard.press('Control+s'); await settle(); await reopen();
    ok('tras guardar no queda nada pendiente', await pending(mine).count() === 0);
    if (await later.isVisible()) await later.click();
    await bar('Nueva').click(); await settle(); await page.locator('.template', { hasText: 'Web zonal' }).click(); await tab('Propiedades'); await name.fill(mine + ' tirar'); await name.press('Tab');
    await written(); await reopen(); await pending(mine + ' tirar').getByRole('button', { name: 'Descartar' }).click(); await settle(); await reopen();
    ok('lo descartado no vuelve', await pending(mine + ' tirar').count() === 0);
    if (await later.isVisible()) await later.click();
  }

  ok('sin errores de página', errors.length === 0 && !(await page.locator('#blazor-error-ui').isVisible()), errors.join(' | '));
  return log.join('\n');
}

export function rect(el) { const r = el.getBoundingClientRect(); return [r.left, r.top, r.width, r.height, el.parentElement.querySelector(".canvas-tools")?.offsetHeight ?? 0]; }
export function watch(el, net) {
  const send = () => { if (el.isConnected) net.invokeMethodAsync("Resized", rect(el)).catch(() => {}); };
  new ResizeObserver(send).observe(el);
  addEventListener("resize", send);
  el.addEventListener("keydown", e => { if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "d") e.preventDefault(); });
  el.addEventListener("pointerdown", e => { el.focus({ preventScroll: true }); el.setPointerCapture(e.pointerId); });
}
/** Parte cada texto en las líneas que caben en su ancho. SVG no lo hace solo. */
export function wrapText(items) {
  const g = document.createElement("canvas").getContext("2d"), family = getComputedStyle(document.body).fontFamily;
  return items.map(({ text, width, size, bold, italic }) => {
    g.font = `${italic ? "italic " : ""}${bold ? 600 : 400} ${size}px ${family}`;
    const fits = s => g.measureText(s).width <= width, lines = [];
    for (const paragraph of text.split("\n")) {
      let line = "";
      for (let word of paragraph.split(" ")) {
        const joined = line ? line + " " + word : word;
        if (fits(joined)) { line = joined; continue; }
        if (line) lines.push(line);
        while (!fits(word) && [...word].length > 1) {
          const chars = [...word]; let n = 1;
          while (n < chars.length && fits(chars.slice(0, n + 1).join(""))) n++;
          lines.push(chars.slice(0, n).join("")); word = chars.slice(n).join("");
        }
        line = word;
      }
      lines.push(line);
    }
    return lines;
  });
}

const PAINT = ["fill", "fill-opacity", "stroke", "stroke-opacity", "stroke-width", "stroke-dasharray", "stroke-linejoin", "paint-order", "opacity",
  "font-family", "font-size", "font-style", "font-weight", "text-decoration-line", "text-anchor"];
const MAX_SIDE = 16000, MAX_PIXELS = 120e6; // por encima, el navegador devuelve un lienzo vacío

/** Dibuja el diagrama completo y devuelve el lienzo. */
async function paintDiagram(transparent, marks, scale, maxPixels = MAX_PIXELS) {
  const copy = document.querySelector("svg.canvas").cloneNode(true);
  copy.querySelectorAll(".route, .port, .edge, .grip, .rubber, .drop, .flight, .guide, .marquee, #grid" + (marks ? "" : ", .badge")).forEach(e => e.remove());
  copy.querySelector(":scope > rect").remove();
  const drop = marks ? /^is-(?!broken|unknown)/ : /^is-/;
  copy.querySelectorAll("[class]").forEach(e => [...e.classList].filter(c => drop.test(c)).forEach(c => e.classList.remove(c)));
  const world = copy.querySelector(":scope > g");
  world.removeAttribute("transform");
  copy.style.cssText = "position:fixed;left:-99999px;top:0";
  document.body.append(copy);
  let box;
  try {
    // Fuera de la página no hay hoja de estilos: cada elemento lleva la suya.
    const all = [...copy.querySelectorAll("*")], paint = all.map(e => { const s = getComputedStyle(e); return PAINT.map(p => s.getPropertyValue(p)); });
    all.forEach((e, i) => PAINT.forEach((p, j) => e.style.setProperty(p, paint[i][j])));
    copy.querySelectorAll("text").forEach(t => { if (t.style.stroke !== "none") t.style.stroke = "#fff"; });
    box = world.getBBox();
  } finally { copy.remove(); }

  const icons = new Map();
  await Promise.all([...copy.querySelectorAll("image")].map(async i => {
    const url = i.getAttribute("href");
    if (!icons.has(url)) icons.set(url, dataUrl(url));
    i.setAttribute("href", await icons.get(url));
  }));

  const pad = 24, w = box.width + 2 * pad, h = box.height + 2 * pad;
  const k = Math.min(scale, MAX_SIDE / w, MAX_SIDE / h, Math.sqrt(maxPixels / (w * h)));
  const canvas = document.createElement("canvas");
  canvas.width = Math.round(w * k); canvas.height = Math.round(h * k);
  copy.removeAttribute("style");
  copy.setAttribute("viewBox", `${box.x - pad} ${box.y - pad} ${w} ${h}`);
  copy.setAttribute("width", canvas.width); copy.setAttribute("height", canvas.height);
  const src = URL.createObjectURL(new Blob([new XMLSerializer().serializeToString(copy)], { type: "image/svg+xml" }));
  try {
    const img = new Image();
    img.src = src;
    await img.decode();
    const g = canvas.getContext("2d");
    if (!transparent) { g.fillStyle = "#fff"; g.fillRect(0, 0, canvas.width, canvas.height); }
    g.drawImage(img, 0, 0, canvas.width, canvas.height);
  } finally { URL.revokeObjectURL(src); }
  return canvas;
}
async function toPng(canvas) {
  const png = await new Promise(done => canvas.toBlob(done, "image/png"));
  if (!png) throw new Error("PNG vacío");
  return png;
}
/** Descarga el diagrama en un PNG. Devuelve [ancho, alto], o nada si no se ha podido entregar. */
export async function exportPng(name, transparent, marks, scale) {
  const canvas = await paintDiagram(transparent, marks, scale);
  return await download(name, "image/png", await toPng(canvas)) ? [canvas.width, canvas.height] : [];
}
/** El diagrama para incrustarlo en un documento: nítido al imprimir, sin que el archivo pese demasiado. */
export async function diagramPng() {
  return new Uint8Array(await (await toPng(await paintDiagram(false, false, 2, 24e6))).arrayBuffer());
}
async function dataUrl(url) {
  if (url.startsWith("data:")) return url;
  const r = await fetch(url);
  if (!r.ok) throw new Error(`Icono no disponible: ${url}`);
  const text = await r.text();
  return "data:image/svg+xml;charset=utf-8," + encodeURIComponent(text);
}
let host;
/** Desde ahora los archivos se entregan a la aplicación: el navegador integrado en Android no sabe descargar. */
export function shareWith(net) { host = net; }
/** Falso si no se ha podido entregar; la aplicación ya lo ha dicho. */
export async function download(name, type, data) {
  if (host) return await host.invokeMethodAsync("ShareFile", name, type, new Uint8Array(await new Blob([data]).arrayBuffer()));
  const a = document.createElement("a");
  a.href = URL.createObjectURL(new Blob([data], { type }));
  a.download = name;
  a.click();
  setTimeout(() => URL.revokeObjectURL(a.href), 10000);
  return true;
}
/** Atajos que valen en cualquier parte: Ctrl+K, ? y Ctrl+S. */
export function shortcuts(net) {
  addEventListener("keydown", e => {
    const ctrl = (e.ctrlKey || e.metaKey) && !e.shiftKey && !e.altKey, key = e.key.toLowerCase();
    const typing = document.activeElement?.matches("input, textarea, select");
    if (ctrl && key === "k" || key === "?" && !typing && !e.ctrlKey && !e.metaKey) {
      e.preventDefault();
      if (!e.repeat && !document.querySelector("dialog[open]")) net.invokeMethodAsync(key === "k" ? "FindShortcut" : "HelpShortcut").catch(() => {});
      return;
    }
    if (!ctrl || key !== "s") return;
    e.preventDefault();
    // Antes de guardar sale del campo activo: lo que se está escribiendo también cuenta.
    if (e.repeat || document.querySelector("dialog[open]")) return;
    const field = document.activeElement;
    field?.blur?.();
    if (field?.isConnected) field.focus?.({ preventScroll: true });
    net.invokeMethodAsync("SaveShortcut").catch(() => {});
  });
}
const ask = e => e.preventDefault();
/** Con cambios sin guardar, el navegador pregunta antes de cerrar la página. */
export function guardClose(on) { (on ? addEventListener : removeEventListener)("beforeunload", ask); }
/** Avisa de si caben los paneles junto al diagrama: ahora y cada vez que cambie. */
export function watchWidth(net) {
  const q = matchMedia("(max-width: 900px)"), send = () => net.invokeMethodAsync("Narrow", q.matches).catch(() => {});
  q.addEventListener("change", send);
  send();
}
// El menú puede salir justo debajo del dedo que lo abre: al levantarlo no se elige nada. Con el teclado, detail es 0.
let pressed = null;
addEventListener("pointerdown", e => pressed = e.target, true);
addEventListener("click", e => {
  const menu = e.detail > 0 && e.target.closest?.(".floating");
  if (menu && !menu.contains(pressed)) { e.stopPropagation(); e.preventDefault(); }
}, true);
// Buscar se cierra al pulsar fuera: en una tablet no hay Esc. Arrastrar desde dentro, por ejemplo al seleccionar texto, no cuenta.
addEventListener("click", e => {
  if (!e.target.matches?.("dialog.finder") || pressed !== e.target) return;
  const r = e.target.getBoundingClientRect();
  if (e.clientX < r.left || e.clientX > r.right || e.clientY < r.top || e.clientY > r.bottom) e.target.close();
});
/** Sale del campo en el que se escribe, para que su contenido llegue al diseño. */
export function leaveField() { if (document.activeElement?.matches("input, textarea")) document.activeElement.blur(); }
/** Cierra el diálogo de encima. Falso si no hay ninguno. */
export function closeTopDialog() {
  const top = [...document.querySelectorAll("dialog[open]")].at(-1);
  top?.close();
  return !!top;
}
export function showDialog(el) { if (!el.open) el.showModal(); }
export function closeDialog(el) { el.close(); }
export function focusCanvas() { document.querySelector("svg.canvas")?.focus({ preventScroll: true }); }
export function showOptions(el) { el?.scrollIntoView?.({ block: "nearest" }); el?.querySelector?.(".is-at")?.scrollIntoView({ block: "nearest" }); }
export function scrollToOption(el) { el.querySelector("[aria-selected=true]")?.scrollIntoView({ block: "nearest" }); }
// Las flechas eligen en la lista: no deben mover el cursor dentro del texto.
addEventListener("keydown", e => { if (e.target.id === "finder-q" && (e.key === "ArrowUp" || e.key === "ArrowDown")) e.preventDefault(); });

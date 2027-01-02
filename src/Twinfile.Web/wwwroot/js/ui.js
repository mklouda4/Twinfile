// Společné pomůcky správce souborů: překlad, komunikace se serverem, dialogy a seznam, který kreslí jen viditelné řádky.

/** Na serveru jsou jen přidané servery, bez místních disků, Gitu a příkazové řádky. */
export const shared = document.getElementById("explorer").hasAttribute("data-shared");

export async function api(path, body, options = {}) {
  const response = await fetch("api/" + path, body === undefined ? options : {
    ...options,
    method: "POST",
    headers: { "Content-Type": "application/json", "X-Twinfile": "1" },
    body: JSON.stringify(body)
  });
  if (response.ok) return response.status === 204 || response.headers.get("Content-Length") === "0" ? null : response.json();
  const failure = await response.json().catch(() => null);
  throw Object.assign(new Error(await problem(response.status, () => failure)), { server: failure?.server });
}

export async function problem(status, read) {
  if (status === 401 && shared) return t("Přihlášení vypršelo, načti stránku znovu.");
  if (status === 401) return t("Web byl spuštěn znovu. Otevři adresu s klíčem, kterou vypsal web.ps1.");
  const body = await Promise.resolve().then(read).catch(() => null);
  return body?.error ?? t("Server odpověděl chybou {0}.", status);
}

// ---------- jazyk ----------

let texts = {};
let culture = "cs-CZ";
/** Klíčem překladu je český text, stejně jako v desktopu. */
export const t = (czech, ...values) => (texts[czech] ?? czech).replace(/\{(\d)\}/g, (all, i) => values[i] ?? all);
const loaded = await fetch("api/texts").then(r => r.ok ? r.json() : null).catch(() => null);
if (loaded) ({ texts, culture } = loaded);

const timeFormat = new Intl.DateTimeFormat(culture, { day: "numeric", month: "numeric", year: "numeric", hour: "numeric", minute: "2-digit" });
const numberFormat = new Intl.NumberFormat(culture);
export const collator = new Intl.Collator(culture, { numeric: true, sensitivity: "base" });
export const time = value => timeFormat.format(new Date(value));
export const number = n => numberFormat.format(n);

export const size = bytes => {
  if (bytes < 1024) return `${bytes} B`;
  const units = ["kB", "MB", "GB", "TB", "PB"];
  let unit = -1;
  do { bytes /= 1024; unit++; } while (bytes >= 1024 && unit < units.length - 1);
  return `${bytes.toLocaleString(culture, { maximumFractionDigits: bytes < 10 ? 1 : 0 })} ${units[unit]}`;
};

export const count = (n, one, few, many) => `${number(n)} ${t(n === 1 ? one : n >= 2 && n <= 4 ? few : many)}`;
export const items = n => count(n, "položka", "položky", "položek");
export const what = list => list.length === 1 ? `„${list[0].name}“` : items(list.length);

// ---------- prvky ----------

export const el = (tag, props = {}, ...children) => {
  const node = Object.assign(document.createElement(tag), props);
  node.append(...children);
  return node;
};

export const icon = name => {
  const ns = "http://www.w3.org/2000/svg";
  const svg = document.createElementNS(ns, "svg");
  for (const [k, v] of Object.entries({ class: "icon", viewBox: "0 0 24 24", fill: "none", stroke: "currentColor", "stroke-width": 2, "stroke-linecap": "round", "stroke-linejoin": "round", "aria-hidden": "true" })) svg.setAttribute(k, v);
  const use = document.createElementNS(ns, "use");
  use.setAttribute("href", "icons.svg#" + name);
  svg.append(use);
  return svg;
};

export const button = (label, onclick, { icon: name, kind = "small", title } = {}) =>
  el("button", { type: "button", className: "btn " + kind, onclick, title: title ?? "" }, ...(name ? [icon(name)] : []), label);

export const check = (label, checked, onchange) => {
  const input = el("input", { type: "checkbox", checked, onchange });
  return Object.assign(el("label", { className: "check" }, input, label), { input });
};

let toastTimer;
export function toast(text) {
  document.querySelector(".toast")?.remove();
  // V otevřeném dialogu by zpráva zůstala schovaná pod ním.
  ([...document.querySelectorAll("dialog[open]")].at(-1) ?? document.body).append(el("div", { className: "toast", role: "status" }, text));
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => document.querySelector(".toast")?.remove(), 5000);
}

export const guard = action => action().catch(e => toast(e.message));

let dialogs = 0;
function modal(title, className) {
  const heading = el("h2", { id: "ex-dialog-" + ++dialogs }, title);
  const dialog = el("dialog", { className: "modal ex-dialog " + className });
  dialog.setAttribute("aria-labelledby", heading.id);
  return { dialog, heading };
}

/** Dialog; vrátí hodnotu stisknutého tlačítka, nebo "" po Esc. */
export function ask({ title, content = [], buttons, wide = false }) {
  return new Promise(resolve => {
    const { dialog, heading } = modal(title, wide ? "ex-wide" : "");
    const row = el("div", { className: "btn-row end" }, ...buttons.map(b =>
      Object.assign(el("button", { type: "submit", value: b.value, className: "btn " + (b.kind ?? ""), autofocus: !!b.focus, formNoValidate: !b.checks }, b.label))));
    dialog.append(el("form", { method: "dialog", className: "modal-body" }, heading, ...content, row));
    dialog.addEventListener("close", () => { dialog.remove(); resolve(dialog.returnValue); });
    document.body.append(dialog);
    dialog.showModal();
    dialog.querySelector("input[autofocus]")?.select();
  });
}

/** Okno přes celou stránku pro porovnání. */
export function openWindow(title, ...content) {
  const { dialog, heading } = modal(title, "ex-window");
  const close = el("button", { type: "button", className: "btn icon small ghost", title: t("Zavřít"), onclick: () => dialog.close() }, icon("x"));
  close.setAttribute("aria-label", t("Zavřít"));
  dialog.append(el("div", { className: "ex-window-body" }, el("header", {}, heading, close), ...content));
  dialog.addEventListener("close", () => dialog.remove());
  document.body.append(dialog);
  dialog.showModal();
  return dialog;
}

export const dialogOpen = () => document.querySelector("dialog[open]") !== null;

export async function askConflict(name, source, target) {
  const all = check(t("Použít i pro další"), false);
  const line = (label, side) => [el("dt", {}, label), el("dd", {}, `${size(side.size)}, ${time(side.time)}`)];
  const choice = await ask({
    title: t("„{0}“ už v cíli je", name),
    content: [el("dl", { className: "kv" }, ...line(t("Nový"), source), ...line(t("V cíli"), target)), all],
    buttons: [{ label: t("Přeskočit"), value: "Skip", focus: true }, { label: t("Přepsat"), value: "Overwrite" }, { label: t("Přepsat starší"), value: "OverwriteOlder" },
      { label: t("Nechat oba"), value: "KeepBoth" }, { label: t("Zrušit vše"), value: "Cancel" }]
  });
  return { choice: choice || "Cancel", all: all.input.checked };
}

/** Řádek o běžící nebo hotové práci. */
export function jobRow({ title, text, running, value, failed, errors = [], open = false, onClose }) {
  const row = el("div", { className: "ex-job" + (failed ? " failed" : "") });
  const bar = el("progress", { max: 1 });
  bar.setAttribute("aria-label", title);
  if (value !== undefined) bar.value = Math.min(1, value);
  const close = el("button", { type: "button", className: "btn icon small ghost", title: running ? t("Zrušit") : t("Zavřít"), onclick: onClose }, icon("x"));
  close.setAttribute("aria-label", `${running ? t("Zrušit") : t("Zavřít")}: ${title}`);
  row.append(el("strong", {}, title), ...(running ? [bar] : []), el("span", { className: "muted small" }, text), close);
  if (errors.length) {
    row.append(el("details", { open }, el("summary", {}, t("Podrobnosti")), el("ul", {}, ...errors.map(x => el("li", {}, `${x.path}: ${x.message}`)))));
  }
  return row;
}

// ---------- seznam ----------

/**
 * Seznam s kurzorem a označováním. Potomek doplní create(i) pro nový řádek, update(row, item) pro jeho proměnlivou část
 * a key(item), podle kterého se pamatuje označení.
 */
export class VirtualList {
  constructor(list, id) {
    this.list = list;
    this.rows = list.querySelector(".ex-rows");
    this.id = id;
    this.items = [];
    this.cursor = 0;
    this.anchor = 0;
    this.marked = new Set();
    this.drawn = new Map();
    list.addEventListener("scroll", () => this.draw(), { passive: true });
    new ResizeObserver(() => { this.measure(); this.draw(); }).observe(list);
  }

  key(item) { return item; }
  canMark() { return true; }
  update() { }
  changed() { }

  static element(label, multiple) {
    const list = el("div", { className: "ex-list", tabIndex: 0 }, el("div", { className: "ex-rows" }));
    list.setAttribute("role", "listbox");
    list.setAttribute("aria-label", label);
    if (multiple) list.setAttribute("aria-multiselectable", "true");
    list.firstChild.setAttribute("role", "presentation");
    return list;
  }

  measure() {
    this.drawn.clear();
    const probe = el("div", { className: "ex-row" });
    this.rows.append(probe);
    this.height = probe.getBoundingClientRect().height || 28;
    probe.remove();
  }

  moveTo(index) {
    this.cursor = Math.max(0, Math.min(index, this.items.length - 1));
    this.anchor = this.cursor;
    this.reveal();
  }

  /** Posune kurzor; s rozšířením označí všechno od kotvy. */
  step(index, extend) {
    index = Math.max(0, Math.min(index, this.items.length - 1));
    if (extend) this.mark(this.anchor, index);
    else this.anchor = index;
    this.cursor = index;
    this.reveal();
  }

  mark(from, to) {
    this.marked.clear();
    for (let i = Math.min(from, to); i <= Math.max(from, to); i++) if (this.canMark(this.items[i])) this.marked.add(this.key(this.items[i]));
  }

  toggle(index) {
    const item = this.items[index];
    if (!item || !this.canMark(item)) return;
    if (!this.marked.delete(this.key(item))) this.marked.add(this.key(item));
  }

  /** Označené položky, jinak ta pod kurzorem. */
  targets() {
    const marked = this.items.filter(i => this.canMark(i) && this.marked.has(this.key(i)));
    const current = this.items[this.cursor];
    return marked.length ? marked : current && this.canMark(current) ? [current] : [];
  }

  reveal() {
    if (!this.height) this.measure();
    const top = this.cursor * this.height;
    this.rows.style.height = `${this.items.length * this.height}px`;
    if (top < this.list.scrollTop) this.list.scrollTop = top;
    else if (top + this.height > this.list.scrollTop + this.list.clientHeight) this.list.scrollTop = top + this.height - this.list.clientHeight;
    this.draw();
  }

  draw() {
    if (!this.height) return;
    const first = Math.max(0, Math.floor(this.list.scrollTop / this.height) - 5);
    const last = Math.min(this.items.length, Math.ceil((this.list.scrollTop + this.list.clientHeight) / this.height) + 5);
    const nodes = [];
    // Kurzor musí v dokumentu být i mimo výřez, odkazuje na něj aria-activedescendant.
    if (this.cursor < first && this.items.length) nodes.push(this.row(this.cursor));
    for (let i = first; i < last; i++) nodes.push(this.row(i));
    if (this.cursor >= last && this.items.length) nodes.push(this.row(this.cursor));
    // Stejné řádky musí zůstat na místě: po výměně prvku pod myší prohlížeč nepozná dvojklik.
    const wanted = new Set(nodes);
    for (const old of [...this.rows.children]) if (!wanted.has(old)) old.remove();
    nodes.forEach((n, i) => { if (this.rows.children[i] !== n) this.rows.insertBefore(n, this.rows.children[i] ?? null); });
    for (const i of this.drawn.keys()) if (!wanted.has(this.drawn.get(i))) this.drawn.delete(i);
    if (this.items.length) this.list.setAttribute("aria-activedescendant", this.rowId(this.cursor));
    else this.list.removeAttribute("aria-activedescendant");
    this.changed();
  }

  rowId(index) { return `ex-${this.id}-${index}`; }

  row(i) {
    const item = this.items[i];
    let row = this.drawn.get(i);
    if (!row) {
      this.drawn.set(i, row = this.create(i));
      row.classList.add("ex-row");
      row.id = this.rowId(i);
      row.setAttribute("role", "option");
      row.setAttribute("aria-setsize", this.items.length);
      row.setAttribute("aria-posinset", i + 1);
      row.style.translate = `0 ${i * this.height}px`;
    }
    const marked = this.canMark(item) && this.marked.has(this.key(item));
    row.classList.toggle("cursor", i === this.cursor);
    row.classList.toggle("marked", marked);
    row.setAttribute("aria-selected", String(marked));
    this.update(row, item);
    return row;
  }

  /** Řádek podle polohy myši. */
  at(e) {
    const index = Math.floor((e.clientY - this.rows.getBoundingClientRect().top) / this.height);
    return index >= 0 && index < this.items.length ? index : -1;
  }

  /** Klik s označováním; vrátí true, když byl obyčejný a na řádek, kde už kurzor stál. */
  pick(e) {
    const index = this.at(e);
    if (index < 0) return false;
    const again = index === this.cursor;
    let plain = false;
    if (e.shiftKey) { this.mark(this.anchor, index); this.cursor = index; }
    else if (e.ctrlKey || e.metaKey || e.target.closest(".ex-icon")) { this.toggle(index); this.cursor = this.anchor = index; }
    else { this.marked.clear(); this.cursor = this.anchor = index; plain = true; }
    this.draw();
    return plain && again;
  }

  /** Pohyb a označování klávesnicí; vrátí true, když klávesu použil. */
  navigate(e) {
    const page = Math.max(1, Math.floor(this.list.clientHeight / this.height) - 1);
    const moves = { ArrowDown: this.cursor + 1, ArrowUp: this.cursor - 1, PageDown: this.cursor + page, PageUp: this.cursor - page, Home: 0, End: this.items.length - 1 };
    if (e.altKey) return false;
    if (e.key in moves && !e.ctrlKey) this.step(moves[e.key], e.shiftKey);
    else if (e.key === "Insert") { this.toggle(this.cursor); this.step(this.cursor + 1); }
    else if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "a") { this.items.forEach(i => this.canMark(i) && this.marked.add(this.key(i))); this.draw(); }
    else return false;
    return true;
  }
}

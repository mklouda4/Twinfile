// Správce souborů se dvěma panely.
import { VirtualList, api, ask, askConflict, collator, count, dialogOpen, el, guard, icon, jobRow, number, shared, size, t, time, toast, what, items as itemCount } from "./ui.js";
import { Tree } from "./tree.js";
import { Sidebar } from "./sidebar.js";
import { attachMenu, openMenu } from "./menu.js";
import { chosen, dropped, upload } from "./upload.js";
import { compareFolders, openDiff } from "./compare.js";
import { CommandLine } from "./shell.js";
import { gitLabel, gitMenu, stateMark, stateName } from "./git.js";

const root = document.getElementById("explorer");
const live = document.getElementById("ex-live");
const jobsBox = root.querySelector(".ex-jobs");
const uploadsBox = root.querySelector(".ex-uploads");
const treeNode = root.querySelector(".ex-tree");
const storageKey = "twinfile-explorer";
const images = /\.(png|jpe?g|gif|webp|avif|bmp)$/i;

let saved = {};
try { saved = JSON.parse(localStorage.getItem(storageKey)) ?? {}; } catch { /* zakázané nebo poškozené úložiště */ }
const save = () => {
  try {
    localStorage.setItem(storageKey, JSON.stringify({ single: root.classList.contains("single"), tree: root.classList.contains("with-tree"), hidden: showHidden, compare: comparing, shell: shell?.kind.value, panels: panels.map(p => ({ path: p.path, sort: p.sort })) }));
  } catch { /* příště se začne odznovu */ }
};

/** Stejně jako v desktopu: skryté soubory se standardně neukazují ani neporovnávají. */
let showHidden = saved.hidden === true;
const comparing = { recursive: true, byContent: false, ignoreTime: false, ...saved.compare };

// ---------- panel ----------

class Panel extends VirtualList {
  constructor(node, index) {
    super(node.querySelector(".ex-list"), index);
    this.node = node;
    this.input = node.querySelector("input");
    this.error = node.querySelector(".ex-error");
    this.status = node.querySelector(".ex-status");
    this.index = index;
    this.sort = saved.panels?.[index]?.sort ?? { key: "name", desc: false };
    this.path = "";
    this.request = 0;
    this.sizes = new Map();
    this.measured = new Map(); // jméno → datum změny, pro které velikost platí
    this.lastMarked = new Set();
    this.measuring = null;
    this.measureAll = false;

    node.addEventListener("focusin", () => activate(this));
    node.addEventListener("pointerdown", () => activate(this));
    node.querySelector("form").addEventListener("submit", e => { e.preventDefault(); this.open(this.input.value).then(ok => { if (ok) { this.edit(false); this.list.focus(); } }); });
    this.input.addEventListener("keydown", e => { if (e.key === "Escape") { this.input.value = this.path; this.edit(false); this.list.focus(); } });
    // Přepnutí do jiného okna rozepsanou cestu nezavře.
    this.input.addEventListener("blur", () => { if (document.hasFocus()) this.edit(false); });
    this.crumbs = node.querySelector(".ex-crumbs");
    this.crumbs.addEventListener("click", e => {
      const crumb = e.target.closest("button[data-path]");
      if (crumb) this.open(crumb.dataset.path, crumb.dataset.next).then(ok => ok && this.list.focus());
      else this.edit(true);
    });
    new ResizeObserver(() => this.crumbs.scrollLeft = this.crumbs.scrollWidth).observe(this.crumbs);
    node.querySelector("[data-up]").addEventListener("click", () => this.up());
    node.querySelector("[data-refresh]").addEventListener("click", () => this.reload());
    this.gitButton = node.querySelector(".ex-git");
    this.gitButton.addEventListener("click", () => this.openGit());
    this.pinButton = node.querySelector("[data-pin]");
    this.empty = node.querySelector(".ex-empty");
    this.empty?.querySelector("button").addEventListener("click", () => sidebar?.addServer().run());
    this.leaveButton = node.querySelector("[data-disconnect]");
    this.leaveButton.addEventListener("click", () => {
      const name = sidebar?.serverOf(this.path);
      if (name) guard(async () => { await sidebar.disconnect(name); this.list.focus(); });
    });
    for (const b of node.querySelectorAll("[data-sort]")) b.addEventListener("click", () => this.sortBy(b.dataset.sort));

    this.list.addEventListener("keydown", e => this.press(e));
    this.list.addEventListener("click", e => this.click(e));
    this.list.addEventListener("dblclick", e => { if (this.at(e) >= 0) this.enter(); });
    this.list.addEventListener("contextmenu", e => this.context(e));
    this.list.addEventListener("dragstart", e => this.dragStart(e));
    this.list.addEventListener("dragend", () => { dragged = null; });
    node.addEventListener("dragover", e => this.dragOver(e));
    node.addEventListener("dragleave", e => { if (!node.contains(e.relatedTarget)) this.dropMark(-2); });
    node.addEventListener("drop", e => this.drop(e));
  }

  key(item) { return item.name; }
  canMark(item) { return !item.up; }
  changed() { this.measureFolders(); this.describe(); }

  // Velikosti složek se počítají samy, nebo (na síti, v archivu a když je to vypnuté) až po označení. Po novém označení znovu.
  needsMeasuring(item) { return item.dir && !item.up && !item.link && this.measured.get(item.name) !== item.time && !sidebar?.serverOf(this.path); }

  nextToMeasure() {
    const all = this.measureAll && this.node.offsetParent !== null;
    return (this.marked.size ? this.items.find(i => this.marked.has(i.name) && this.needsMeasuring(i)) : undefined)
      ?? (all ? this.items.find(i => this.needsMeasuring(i)) : undefined);
  }

  measureFolders() {
    for (const name of this.marked) if (!this.lastMarked.has(name)) this.measured.delete(name);
    this.lastMarked = new Set(this.marked);
    if (!this.measuring) { this.measureNext(); return; }
    const { name, path, stop } = this.measuring;
    // Označená složka nečeká, až se dopočítá jiná.
    if (path !== this.path || !this.marked.has(name) && (!this.measureAll || this.marked.size && this.marked.has(this.nextToMeasure()?.name))) stop.abort();
  }

  async measureNext() {
    let news = false;
    for (let item; (item = this.nextToMeasure());) {
      const { path } = this;
      const { stop } = this.measuring = { name: item.name, path, stop: new AbortController() };
      this.showSize(item.name);
      let total = null;
      try { total = await api("size?path=" + encodeURIComponent(this.full(item)), undefined, { signal: stop.signal }); } catch { /* zrušeno, nebo složka mezitím zmizela */ }
      this.measuring = null;
      if (path !== this.path) continue;
      if (!stop.signal.aborted) {
        if (total) this.sizes.set(item.name, total);
        this.measured.set(item.name, item.time);
        news = true;
      }
      this.showSize(item.name);
      this.describe();
    }
    if (news && this.sort.key === "size") {
      // Až nakonec, aby řádky během počítání neskákaly.
      const name = this.items[this.cursor]?.name;
      this.order();
      this.cursor = this.anchor = Math.max(0, this.items.findIndex(i => i.name === name));
      this.draw();
    }
  }

  sizeOf(item) { return item.dir ? this.sizes.get(item.name)?.bytes ?? 0 : item.size; }

  sizeText(item) {
    if (!item.dir) return size(item.size);
    const total = this.sizes.get(item.name);
    return total ? (total.partial ? "≥ " : "") + size(total.bytes) : this.measuring?.name === item.name && this.measuring.path === this.path ? "…" : "";
  }

  showSize(name) {
    const index = this.items.findIndex(i => i.name === name);
    const row = this.drawn.get(index);
    if (!row) return;
    row.querySelector(".ex-size").textContent = this.sizeText(this.items[index]);
    this.describeRow(row, this.items[index]);
  }

  /** Přepne klikací cestu na psaní a zpátky. */
  edit(on) {
    this.input.hidden = !on;
    this.crumbs.hidden = on;
    if (on) { this.input.focus(); this.input.select(); }
    else this.crumbs.scrollLeft = this.crumbs.scrollWidth;
  }

  showParts(parts) {
    this.crumbs.firstElementChild.replaceChildren(...parts.map((part, i) => {
      const last = i === parts.length - 1;
      const button = el("button", { type: "button", title: last ? t("Upravit cestu") : "" }, part.text);
      if (last) button.setAttribute("aria-current", "page");
      else Object.assign(button.dataset, { path: part.path, next: parts[i + 1].text });
      return el("li", {}, button);
    }));
    this.crumbs.scrollLeft = this.crumbs.scrollWidth;
  }

  showEmpty(on) {
    if (this.empty) this.empty.hidden = !on;
    this.pinButton.hidden = on;
  }

  /** Panel bez složky. Na serveru není žádná výchozí, dokud si uživatel nějaký server neotevře. */
  clear() {
    this.request++;
    Object.assign(this, { path: "", parent: null, items: [], marked: new Set(), cursor: 0, anchor: 0 });
    this.input.value = "";
    this.showParts([]);
    this.leaveButton.hidden = this.error.hidden = true;
    this.node.removeAttribute("aria-busy");
    this.showEmpty(true);
    this.showGit(null);
    save();
  }

  /** Na nepřipojený server se nejdřív připojí; s quiet se jen vrátí false. */
  async open(path, select, quiet = false) {
    const request = ++this.request;
    this.node.setAttribute("aria-busy", "true");
    try {
      const data = await api("list?path=" + encodeURIComponent(path));
      if (request !== this.request) return false;
      const same = data.path === this.path;
      if (!same) { this.sizes.clear(); this.measured.clear(); }
      if (this.measureAll && !data.measureAll) { this.sizes.clear(); this.measured.clear(); }
      this.measureAll = data.measureAll;
      Object.assign(this, { path: data.path, parent: data.parent, separator: data.separator, canWrite: data.canWrite, recycle: data.recycle });
      this.input.value = data.path;
      this.showParts(data.parts);
      this.leaveButton.hidden = !sidebar?.serverOf(data.path);
      this.input.scrollLeft = this.input.scrollWidth;
      this.error.hidden = true;
      this.showEmpty(false);
      const items = data.items.filter(i => showHidden || !i.hidden);
      const names = new Set(items.map(i => i.name));
      this.marked = same ? new Set([...this.marked].filter(n => names.has(n))) : new Set();
      const keep = select ?? (same ? this.items[this.cursor]?.name : undefined);
      const position = same ? this.cursor : 0;
      this.items = items;
      this.order();
      const found = keep === undefined ? -1 : this.items.findIndex(i => i.name === keep);
      this.moveTo(found >= 0 ? found : Math.min(position, this.items.length - 1));
      if (!same) this.showGit(null);
      this.loadGit();
      if (this === active) follow();
      save();
      return true;
    } catch (e) {
      if (request !== this.request) return false;
      if (e.server && sidebar && !quiet) {
        try {
          if (await sidebar.connect(e.server)) return request === this.request && await this.open(path, select, true);
          this.input.value = this.path;
          return false;
        } catch (failure) {
          e = failure;
        }
      }
      if (request === this.request) {
        this.error.textContent = e.message;
        this.error.hidden = false;
        if (document.activeElement !== this.input) this.input.value = this.path;
      }
      return false;
    } finally {
      if (request === this.request) this.node.removeAttribute("aria-busy");
    }
  }

  /** Stav gitu se dočte až po výpisu složky, aby na něj seznam nečekal. */
  async loadGit() {
    this.gitLoading?.abort();
    const loading = this.gitLoading = new AbortController();
    const path = this.path;
    const git = this.separator === "/" && path.includes("|") ? null : await api("git?path=" + encodeURIComponent(path), undefined, { signal: loading.signal }).catch(() => null);
    if (!loading.signal.aborted && path === this.path) this.showGit(git);
  }

  showGit(git) {
    this.git = git;
    this.gitButton.hidden = !git;
    if (git) {
      const { content, text } = gitLabel(git);
      this.gitButton.replaceChildren(...content);
      this.gitButton.setAttribute("aria-label", text);
      this.gitButton.title = text + " (Ctrl+Shift+G)";
    }
    this.draw();
  }

  openGit() {
    if (!this.git) return toast(t("Tahle složka není v repozitáři Gitu."));
    guard(() => gitMenu(this.gitButton, this.git, { watch, done: gitDone }));
  }

  update(row, item) {
    const state = this.git && !item.up ? this.git.untracked ? "Untracked" : this.git.marks[item.name] ?? "" : "";
    if ((row.dataset.git ?? "") === state) return;
    row.dataset.git = state;
    row.querySelector(".git-mark")?.remove();
    if (state) row.querySelector(".ex-name").after(stateMark(state, item.dir));
    this.describeRow(row, item);
  }

  describeRow(row, item) {
    const state = row.dataset.git;
    row.setAttribute("aria-label", this.label(item) + (state ? `, git: ${stateName(state)}` : ""));
  }

  label(item) {
    return item.up ? t("O složku výš") : `${item.name}, ${[item.dir && t("složka"), this.sizeText(item)].filter(Boolean).join(", ")}, ${time(item.time)}`;
  }

  /** Na přání uživatele se znovu spočítají i velikosti složek. */
  reload() { this.measured.clear(); return this.refresh(); }

  refresh(select) { return this.path ? this.open(this.path, select) : Promise.resolve(false); }

  up() {
    if (!this.parent) return;
    const inside = this.path.indexOf("|");
    const inner = inside < 0 ? "" : this.path.slice(inside + 1);
    const name = lastName(inside < 0 ? this.path : inner && inner !== "/" ? inner : this.path.slice(0, inside));
    return this.open(this.parent, name);
  }

  order() {
    const { key, desc } = this.sort;
    const by = key === "size" ? (a, b) => this.sizeOf(a) - this.sizeOf(b) : key === "time" ? (a, b) => (a.time < b.time ? -1 : a.time > b.time ? 1 : 0) : () => 0;
    const names = (a, b) => collator.compare(a.name, b.name);
    const files = this.items.filter(i => !i.up);
    files.sort((a, b) => (b.dir - a.dir) || (desc ? -1 : 1) * (by(a, b) || names(a, b)));
    this.drawn.clear();
    this.items = this.parent ? [{ name: "..", dir: true, up: true }, ...files] : files;
    for (const b of this.node.querySelectorAll("[data-sort]")) {
      const active = b.dataset.sort === key;
      b.classList.toggle("active", active);
      b.classList.toggle("desc", active && desc);
      b.setAttribute("aria-label", b.textContent + (active ? (desc ? t(", seřazeno sestupně") : t(", seřazeno vzestupně")) : ""));
    }
  }

  sortBy(key) {
    const name = this.items[this.cursor]?.name;
    this.sort = { key, desc: this.sort.key === key && !this.sort.desc };
    this.order();
    this.moveTo(Math.max(0, this.items.findIndex(i => i.name === name)));
    save();
  }

  create(i) {
    const item = this.items[i];
    const row = el("div", { draggable: !item.up });
    row.classList.toggle("hidden-file", !!item.hidden);
    const kind = item.up ? "arrow-up" : item.dir ? "folder" : item.archive ? "archive" : "file";
    row.setAttribute("aria-label", this.label(item));
    row.append(el("span", { className: "ex-icon" }, icon(kind)), el("span", { className: "ex-name", title: item.name }, item.name),
      el("span", { className: "ex-size" }, item.up ? "" : this.sizeText(item)), el("span", { className: "ex-time" }, item.time ? time(item.time) : ""));
    return row;
  }

  describe() {
    const files = this.items.filter(i => !i.up);
    const selected = files.filter(i => this.marked.has(i.name));
    const list = selected.length ? selected : files;
    const bytes = list.reduce((sum, i) => sum + (selected.length || this.measureAll ? this.sizeOf(i) : i.size), 0);
    this.status.textContent = (selected.length ? t("Označeno {0} z {1}", number(selected.length), number(files.length)) : itemCount(files.length)) + `, ${size(bytes)}` + (list.some(i => this.needsMeasuring(i)) && (selected.length || this.measureAll) ? " …" : "")
      + (this.canWrite === false ? t(", jen pro čtení") : "");
  }

  full(item) {
    const base = this.path;
    return base.endsWith("/") || base.endsWith("\\") || base.endsWith(this.separator) ? base + item.name : base + this.separator + item.name;
  }

  async enter() {
    const item = this.items[this.cursor];
    if (!item) return;
    if (item.up) await this.up();
    else if (item.dir) await this.open(this.full(item));
    else if (item.archive) await this.open(this.full(item) + "|/");
    else await view(this, item);
  }

  click(e) {
    // Na dotyku není dvojklik, druhé ťuknutí na vybraný řádek otevírá.
    if (this.pick(e) && matchMedia("(pointer: coarse)").matches) this.enter();
  }

  /** Pravé tlačítko na složce nabídne připnutí. */
  context(e) {
    const mouse = e.button === 2;
    const index = mouse ? this.at(e) : this.cursor;
    const item = this.items[index];
    if (!item?.dir || item.up || !sidebar) return;
    e.preventDefault();
    if (!this.marked.has(item.name)) { this.marked.clear(); this.cursor = this.anchor = index; this.draw(); }
    const box = document.getElementById(this.rowId(index))?.getBoundingClientRect() ?? this.list.getBoundingClientRect();
    openMenu(item.name, pinMenu(this.full(item)), mouse ? e.clientX : box.left + 24, mouse ? e.clientY : box.bottom);
  }

  press(e) {
    if (this.navigate(e)) { /* hotovo */ }
    else if (e.altKey) return;
    else if (e.key === "Enter" && e.ctrlKey) { const item = this.items[this.cursor]; if (item && !item.up) shell?.insert(item.name); }
    else if (e.key === "Enter") this.enter();
    else if (e.key === "Backspace") this.up();
    else if (e.key === "Tab" && !e.shiftKey) other().list.focus();
    else if (e.key === " " && !typed) { this.toggle(this.cursor); this.draw(); }
    else if (e.key === "Escape") { this.marked.clear(); this.draw(); }
    else if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "r") this.reload();
    else if (e.key.length === 1 && !e.ctrlKey && !e.metaKey) this.find(e.key);
    else return;
    e.preventDefault();
  }

  /** Psaní skočí na jméno, které tak začíná. */
  find(letter) {
    typed += letter;
    clearTimeout(typedTimer);
    typedTimer = setTimeout(() => { typed = ""; }, 900);
    const matches = i => collator.compare(this.items[i].name.slice(0, typed.length), typed) === 0;
    for (let n = 0; n < this.items.length; n++) {
      const i = (this.cursor + n + (typed.length === 1 ? 1 : 0)) % this.items.length;
      if (matches(i)) { this.step(i); return; }
    }
  }

  dragStart(e) {
    const index = this.at(e);
    if (index < 0 || this.items[index].up) { e.preventDefault(); return; }
    if (!this.marked.has(this.items[index].name)) { this.marked.clear(); this.cursor = this.anchor = index; this.draw(); }
    dragged = { panel: this, items: this.targets() };
    e.dataTransfer.effectAllowed = "copyMove";
    e.dataTransfer.setData("text/plain", dragged.items.map(i => this.full(i)).join("\n"));
  }

  /** Kam by se pustilo: složka pod myší, jinak celý panel (-1). -2 znamená nikam. */
  dropPlace(e) {
    const outside = !dragged && e.dataTransfer.types.includes("Files");
    if (!dragged && !outside || this.canWrite === false) return -2;
    const index = this.list.contains(e.target) ? this.at(e) : -1;
    const item = this.items[index];
    if (outside) return item?.dir && !item.up ? index : -1;
    if (item?.dir && !(dragged.panel === this && dragged.items.includes(item))) return index;
    return dragged.panel.path === this.path ? -2 : -1;
  }

  dropMark(place) {
    this.node.classList.toggle("drop", place === -1);
    this.rows.querySelectorAll(".drop").forEach(r => r.classList.remove("drop"));
    if (place >= 0) document.getElementById(this.rowId(place))?.classList.add("drop");
  }

  dragOver(e) {
    e.preventDefault();
    const place = this.dropPlace(e);
    this.dropMark(place);
    e.dataTransfer.dropEffect = place === -2 ? "none" : dragged && e.shiftKey ? "move" : "copy";
  }

  drop(e) {
    e.preventDefault();
    const place = this.dropPlace(e);
    this.dropMark(-2);
    if (place === -2) return;
    if (!dragged) {
      const target = place === -1 ? this.path : this.full(this.items[place]);
      const reading = dropped(e.dataTransfer);
      guard(async () => sendFiles(target, await reading));
      return;
    }
    const { panel, items } = dragged;
    dragged = null;
    const target = place === -1 ? this.path : this.items[place].up ? this.parent : this.full(this.items[place]);
    transfer(panel, items, target, e.shiftKey);
  }
}

let typed = "";
let typedTimer;
let dragged = null;
let active;
const panels = [...root.querySelectorAll(".ex-panel")].map((node, i) => new Panel(node, i));
const shell = shared ? null : new CommandLine(root.querySelector(".ex-shell"), {
  // Svislice je jen v cestách na server a dovnitř archivu.
  folder: () => active?.path && !active.path.includes("|") ? active.path : null,
  go: path => active.open(path),
  done: () => { for (const p of panels) p.refresh(); },
  leave: () => active.list.focus(),
  kind: saved.shell,
  onKind: () => save()
});
const other = () => panels.find(p => p !== active);

function activate(panel) {
  if (active === panel) return;
  active = panel;
  for (const p of panels) p.node.classList.toggle("active", p === panel);
  follow();
}

// ---------- příkazy ----------

async function transfer(panel, list, target, move) {
  if (!list.length) return toast(t("Není nic vybráno."));
  const input = el("input", { type: "text", value: target, required: true, autofocus: true, spellcheck: false });
  const verb = move ? t("Přesunout") : t("Kopírovat");
  const answer = await ask({
    title: `${verb} ${what(list)}`,
    content: [el("label", { className: "field" }, t("Do složky"), input)],
    buttons: [{ label: verb, value: "ok", kind: "primary", checks: true }, { label: t("Zrušit"), value: "" }]
  });
  if (answer !== "ok") return;
  await guard(async () => {
    const request = { paths: list.map(i => panel.full(i)), target: input.value, move };
    if ((await api("copy", request)).same) {
      const copy = await ask({
        title: t("Kopírovat {0} do stejné složky?", what(list)),
        content: [el("p", {}, t("Kopie dostane nové jméno, původní zůstane beze změny."))],
        buttons: [{ label: t("Vytvořit kopii"), value: "ok", kind: "primary", focus: true }, { label: t("Zrušit"), value: "" }]
      });
      if (copy !== "ok") return;
      await api("copy", { ...request, duplicate: true });
    }
    panel.marked.clear();
    panel.draw();
    watch();
  });
}

async function remove(panel, permanent) {
  const list = panel.targets();
  if (!list.length) return toast(t("Není nic vybráno."));
  const forever = permanent || !panel.recycle;
  const answer = await ask({
    title: forever ? t("Smazat {0} natrvalo?", what(list)) : t("Přesunout {0} do koše?", what(list)),
    content: forever ? [el("p", {}, t("Tohle nejde vrátit."))] : [],
    buttons: [{ label: forever ? t("Smazat natrvalo") : t("Do koše"), value: "ok", kind: forever ? "danger" : "primary", focus: !forever }, { label: t("Zrušit"), value: "", focus: forever }]
  });
  if (answer !== "ok") return;
  await guard(async () => { await api("delete", { paths: list.map(i => panel.full(i)), permanent: forever }); watch(); });
}

async function name(panel, title, value, button, action) {
  const input = el("input", { type: "text", value, required: true, autofocus: true, spellcheck: false });
  if (await ask({ title, content: [el("label", { className: "field" }, t("Název"), input)], buttons: [{ label: button, value: "ok", kind: "primary", checks: true }, { label: t("Zrušit"), value: "" }] }) !== "ok") return;
  await guard(async () => {
    const result = await action(input.value);
    await Promise.all(panels.filter(p => p.path === panel.path).map(p => p.refresh(p === panel ? result.name : undefined)));
  });
}

async function download(panel) {
  const list = panel.targets();
  if (!list.length) return toast(t("Není nic vybráno."));
  await guard(async () => {
    const { id } = await api("download", { paths: list.map(i => panel.full(i)) });
    const link = el("a", { href: "api/download/" + id, download: "" });
    document.body.append(link);
    link.click();
    link.remove();
  });
}

async function view(panel, item) {
  if (!item || item.dir) return;
  const path = encodeURIComponent(panel.full(item));
  await guard(async () => {
    let content;
    if (images.test(item.name)) {
      content = [el("div", { className: "ex-image" }, el("img", { src: "api/image?path=" + path, alt: item.name }))];
    } else {
      const text = el("pre", { className: "ex-text", tabIndex: 0 });
      text.setAttribute("aria-label", t("Obsah souboru"));
      const info = el("span", { className: "muted small" });
      const starts = [0];
      const load = async from => {
        const { size: total, preview } = await api(`preview?path=${path}&from=${from}`);
        text.textContent = preview.text;
        text.scrollTop = 0;
        info.textContent = total === 0 ? t("Soubor je prázdný.") : `${size(total)}, ${preview.encoding}, ${t("bajty {0} až {1}", number(preview.from), number(preview.next))}`;
        back.disabled = starts.length < 2;
        next.disabled = preview.next >= total || preview.next <= preview.from;
        next.value = preview.next;
      };
      const back = el("button", { type: "button", className: "btn small", onclick: () => { starts.pop(); guard(() => load(starts.at(-1))); } }, t("Předchozí část"));
      const next = el("button", { type: "button", className: "btn small", onclick: () => { starts.push(Number(next.value)); guard(() => load(starts.at(-1))); } }, t("Další část"));
      await load(0);
      content = [text, el("div", { className: "btn-row" }, back, next, info)];
    }
    const answer = await ask({ title: item.name, content, wide: true, buttons: [{ label: t("Stáhnout"), value: "download" }, { label: t("Zavřít"), value: "", focus: true }] });
    if (answer === "download") await download({ targets: () => [item], full: i => panel.full(i) });
  });
}

function sendFiles(target, list) {
  return upload(uploadsBox, target, list, text => { live.textContent = text; for (const p of panels) p.refresh(); });
}

const pickers = {
  files: el("input", { type: "file", multiple: true }),
  folder: Object.assign(el("input", { type: "file" }), { webkitdirectory: true })
};
for (const input of Object.values(pickers)) {
  input.addEventListener("change", () => {
    const list = chosen(input);
    input.value = "";
    guard(() => sendFiles(active.path, list));
  });
}
const pick = input => active.canWrite === false ? toast(t("{0} je jen pro čtení.", active.path.split("|")[0])) : input.click();

async function compareFiles() {
  const chosenFiles = active.targets();
  let pair;
  if (active.marked.size === 2 && chosenFiles.every(i => !i.dir)) {
    pair = chosenFiles.map(i => active.full(i));
  } else {
    const item = active.items[active.cursor];
    if (!item || item.dir) return toast(t("Postav kurzor na soubor, který chceš porovnat."));
    const second = other().items.find(i => i.name === item.name && !i.dir) ?? other().items[other().cursor];
    if (!second || second.dir) return toast(t("V druhém panelu není soubor, se kterým by šlo porovnávat."));
    pair = [active.full(item), other().full(second)];
    if (active === panels[1]) pair.reverse();
  }
  await guard(() => openDiff("diff?" + new URLSearchParams({ left: pair[0], right: pair[1] }), ...pair));
}

/** Nabídka míst, disků a serverů pod tlačítkem, stejně jako v desktopu. */
function placesMenu(panel) {
  const entry = item => ({
    label: item.name, icon: item.icon, title: item.path, detail: item.total ? t("volné {0} z {1}", size(item.free), size(item.total)) : "",
    run: () => { activate(panel); item.enter ? item.enter() : panel.open(item.path).then(ok => ok && panel.list.focus()); }
  });
  const entries = sidebar.groups().flatMap(group => [
    ...(group.id === "quick" ? [] : ["-"]), ...(group.id.startsWith("section:") || group.id === "servers" ? [{ heading: group.name }] : []),
    ...group.items.map(entry), ...(group.id === "servers" ? group.menu() : [])
  ]);
  return entries[0] === "-" ? entries.slice(1) : entries;
}

/** Po příkazu gitu se načtou panely v repozitáři. Když složka na druhé větvi není, otevře se jeho kořen. */
async function gitDone(repository) {
  const inside = panels.filter(p => p.path === repository || p.path.startsWith(repository.replace(/[\\/]?$/, p.separator)));
  await Promise.all(inside.map(async p => await p.refresh() || await p.open(repository)));
  active.list.focus();
}

const lastName = path => path.split(/[\\/|]/).filter(Boolean).at(-1) ?? path;
const pinMenu = path => sidebar.pinMenu(path, lastName(path));

let sidebar = null;
let tree = null;
/** Přizpůsobí stránku aktivnímu panelu. Strom jen zvýrazní složku, když je zrovna vidět. Sám nic nerozbaluje ani neposouvá. */
function follow() {
  shell?.update();
  if (tree && active.path) tree.mark(active.path);
}

function showTree(on) {
  root.classList.toggle("with-tree", on);
  root.querySelector("[data-command=tree]").setAttribute("aria-pressed", String(on));
  save();
  follow();
}

function setHidden(on) {
  showHidden = on;
  root.querySelector("[data-command=hidden]").setAttribute("aria-pressed", String(on));
}

const commands = {
  hidden: () => {
    setHidden(!showHidden);
    save();
    for (const p of panels) p.refresh();
  },
  tree: () => showTree(!root.classList.contains("with-tree")),
  upload: () => pick(pickers.files),
  uploadFolder: () => pick(pickers.folder),
  compareFolders: () => guard(() => compareFolders({
    left: panels[0].path, right: panels[1].path, only: [...new Set(panels.flatMap(p => [...p.marked]))], settings: comparing, hidden: showHidden, save, jobsBox, watch,
    refresh: () => { for (const p of panels) p.refresh(); active.list.focus(); }
  })),
  compareFiles,
  view: () => view(active, active.items[active.cursor]?.up ? null : active.items[active.cursor]),
  copy: () => transfer(active, active.targets(), other().path, false),
  move: () => transfer(active, active.targets(), other().path, true),
  folder: () => name(active, t("Nová složka"), "", t("Vytvořit"), value => api("folder", { path: active.path, name: value })),
  rename: () => {
    const item = active.items[active.cursor];
    if (item && !item.up) return name(active, t("Přejmenovat „{0}“", item.name), item.name, t("Přejmenovat"), value => api("rename", { path: active.full(item), name: value }));
  },
  delete: () => remove(active, false),
  download: () => download(active),
  other: () => other().list.focus()
};

function layout(single) {
  root.classList.toggle("single", single);
  for (const b of root.querySelectorAll("[data-panels]")) b.setAttribute("aria-pressed", String((b.dataset.panels === "1") === single));
  save();
}

root.addEventListener("click", e => {
  const command = e.target.closest("[data-command]");
  const layoutButton = e.target.closest("[data-panels]");
  if (command) {
    // Skrytý panel fokus nedostane, dokud není aktivní.
    if (command.dataset.command === "other") activate(other()), active.list.focus();
    else if (commands[command.dataset.command]) commands[command.dataset.command]();
  } else if (layoutButton) layout(layoutButton.dataset.panels === "1");
});

const keys = { F2: "rename", F3: "view", F5: "copy", F6: "move", F7: "folder", F8: "delete" };
addEventListener("keydown", e => {
  if (dialogOpen() || e.altKey || e.metaKey) return;
  const inInput = e.target.matches?.("input");
  if (e.ctrlKey && e.key.toLowerCase() === "l") { e.preventDefault(); layout(!root.classList.contains("single")); }
  else if (e.ctrlKey && e.key.toLowerCase() === "b") { e.preventDefault(); commands.tree(); }
  else if (e.ctrlKey && e.key.toLowerCase() === "h") { e.preventDefault(); commands.hidden(); }
  else if (e.ctrlKey && e.shiftKey && e.key.toLowerCase() === "g") { e.preventDefault(); active.openGit(); }
  else if (e.ctrlKey && e.key.toLowerCase() === "g") { e.preventDefault(); shell?.input.focus(); }
  else if (e.ctrlKey && e.key.toLowerCase() === "d") { e.preventDefault(); e.shiftKey ? commands.compareFiles() : commands.compareFolders(); }
  else if (e.ctrlKey) return;
  else if (keys[e.key]) {
    e.preventDefault();
    if (e.key === "F8" && e.shiftKey) remove(active, true); else commands[keys[e.key]]();
  } else if (e.key === "Delete" && !inInput) { e.preventDefault(); remove(active, e.shiftKey); }
});
// Soubor puštěný mimo panel by jinak prohlížeč otevřel místo stránky.
addEventListener("dragover", e => e.preventDefault());
addEventListener("drop", e => e.preventDefault());

// ---------- úlohy ----------

let watching = null;
let again = false;
const finished = new Set();

/** Sleduje úlohy, dokud nějaká běží. Slib se splní, až jsou všechny hotové. */
function watch() {
  again = true;
  return watching ??= follows().finally(() => { watching = null; });
}

async function follows() {
  try {
    while (again) {
      again = false;
      const jobs = await api("jobs");
      drawJobs(jobs);
      const ended = jobs.filter(j => j.state !== "running" && j.state !== "asking" && !finished.has(j.id));
      if (ended.length) {
        for (const j of ended) {
          finished.add(j.id);
          live.textContent = `${j.title}: ${outcome(j)}`;
          if (j.state === "done") setTimeout(() => close(j.id), 4000);
        }
        await Promise.all(panels.map(p => p.refresh()));
      }
      const asking = jobs.find(j => j.state === "asking");
      if (asking) {
        const { question, name, sourceSize, sourceTime, targetSize, targetTime } = asking.conflict;
        const answer = await askConflict(name, { size: sourceSize, time: sourceTime }, { size: targetSize, time: targetTime });
        // Mezitím mohla odpovědět jiná karta prohlížeče; číslo dotazu zaručí, že se odpověď nepoužije na jiný soubor.
        await api(`jobs/${asking.id}/answer`, { ...answer, question }).catch(() => {});
      }
      if (jobs.some(j => j.state === "running" || j.state === "asking")) {
        again = true;
        await new Promise(r => setTimeout(r, 300));
      }
    }
  } catch (e) {
    toast(e.message);
  }
}

async function close(id) {
  await guard(async () => { await api(`jobs/${id}/close`, {}); drawJobs(await api("jobs")); });
}

const outcome = j => j.state === "done" ? t("hotovo") + (j.skipped ? ", " + t("přeskočeno {0}", number(j.skipped)) : "")
  : j.state === "cancelled" ? t("zrušeno") : j.error ?? count(j.errors.length, "chyba", "chyby", "chyb");

function drawJobs(jobs) {
  const focused = document.activeElement?.closest?.("[data-job]")?.dataset.job;
  const opened = new Set([...jobsBox.querySelectorAll("details[open]")].map(d => d.closest("[data-job]").dataset.job));
  jobsBox.replaceChildren(...jobs.map(j => {
    const running = j.state === "running" || j.state === "asking";
    const p = j.progress;
    const row = jobRow({
      title: j.title, running, failed: j.state === "failed", errors: j.errors, open: opened.has(String(j.id)), onClose: () => close(j.id),
      text: !running ? outcome(j) : !p ? t("připravuji") : `${number(p.filesDone)} / ${number(p.filesTotal)}, ${size(p.bytesDone)} / ${size(p.bytesTotal)}, ${size(Math.round(p.bytesPerSecond))}/s`,
      value: p && p.bytesTotal > 0 ? p.bytesDone / p.bytesTotal : undefined
    });
    row.dataset.job = j.id;
    return row;
  }));
  if (focused) jobsBox.querySelector(`[data-job="${focused}"] button`)?.focus();
}

// ---------- start ----------

activate(panels[0]);
layout(saved.single === true);
setHidden(showHidden);
document.getElementById("ex-language")?.addEventListener("change", e => guard(async () => { await api("language", { code: e.target.value }); location.reload(); }));
try {
  const [places, view] = await Promise.all([api("places"), api("sidebar")]);
  const enter = async path => {
    if (await active.open(path) && matchMedia("(max-width: 50rem)").matches) { showTree(false); active.list.focus(); }
  };
  const home = places.find(p => p.kind === "folder")?.path ?? places[0]?.path;
  const goHome = panel => home ? panel.open(home) : panel.clear();
  const leave = name => Promise.all(panels.filter(p => p.path.startsWith(name + "|")).map(goHome));
  sidebar = new Sidebar(places, view, enter, () => { tree.show(sidebar.groups()); follow(); }, leave);
  tree = new Tree(treeNode, {
    open: place => place.enter ? place.enter() : guard(() => enter(place.path)),
    load: path => sidebar.connected(() => api("folders?path=" + encodeURIComponent(path))),
    menu: (place, x, y) => {
      const entries = place.menu ? place.menu() : place.path ? pinMenu(place.path) : [];
      if (entries.length) openMenu(place.name, entries, x, y);
    }
  });
  tree.show(sidebar.groups());
  for (const p of panels) {
    attachMenu(p.node.querySelector(".ex-places"), t("Disky a složky"), () => placesMenu(p));
    attachMenu(p.node.querySelector("[data-pin]"), t("Připnout složku"), () => pinMenu(p.path));
  }
  // Uložené místo nemusí existovat, třeba odpojený disk.
  await Promise.all(panels.map(async (p, i) => {
    const last = saved.panels?.[i]?.path;
    // K serveru s uloženým heslem se web po svém restartu připojí sám, na jiný by se hned po otevření ptal.
    const quiet = !shared || !view.servers.find(s => last?.startsWith(s.name + "|"))?.remembered;
    if (!last || !await p.open(last, undefined, quiet)) await goHome(p);
  }));
  // Na serveru je strom vidět hned, na mobilu by ale zakryl panely.
  if (saved.tree ?? (shared && !matchMedia("(max-width: 50rem)").matches)) showTree(true);
  active.list.focus();
  watch();
} catch (e) {
  toast(e.message);
}

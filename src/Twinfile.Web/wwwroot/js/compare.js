// Porovnání složek a souborů, stejná pravidla jako v desktopu.
import { VirtualList, api, ask, button, check, count, el, guard, icon, items, number, openWindow, size, t, time, toast } from "./ui.js";

const STATES = { Same: "shodné", LeftOnly: "jen vlevo", RightOnly: "jen vpravo", LeftNewer: "vlevo novější", RightNewer: "vpravo novější", Different: "liší se", Error: "chyba" };
/** Ikona a slovy, co se s položkou stane. */
const describe = ({ action, left, right }) => ({
  CopyToRight: ["arrow-right", right ? t("přepsat vpravo") : t("zkopírovat doprava")],
  CopyToLeft: ["arrow-left", left ? t("přepsat vlevo") : t("zkopírovat doleva")],
  DeleteLeft: ["trash-2", t("smazat vlevo")], DeleteRight: ["trash-2", t("smazat vpravo")], None: [null, t("nechat být")]
})[action];
const last = path => path.split(/[\\/|]/).filter(Boolean).at(-1) ?? path;
const suggested = { LeftOnly: "CopyToRight", LeftNewer: "CopyToRight", RightOnly: "CopyToLeft", RightNewer: "CopyToLeft" };
const possible = (item, action) => item.state !== "Error" && (action === "None" || ((action === "CopyToRight" || action === "DeleteLeft") ? item.left : item.right) !== null);

class CompareList extends VirtualList {
  create(i) {
    const item = this.items[i];
    const side = s => !s ? "" : item.dir ? t("složka") : `${size(s.size)}, ${time(s.time)}`;
    return el("div", { className: "cmp-row" }, el("span", { className: "ex-icon" }, icon(item.dir ? "folder" : "file")),
      el("span", { className: "ex-name", title: item.note ? `${item.path}: ${item.note}` : item.path }, item.path),
      el("span", { className: "cmp-state", title: item.note ?? "" }, t(STATES[item.state])),
      el("span", { className: "cmp-side" }, side(item.left)), el("span", { className: "cmp-action" }), el("span", { className: "cmp-side" }, side(item.right)));
  }

  update(row, item) {
    if (row.dataset.action === item.action) return;
    row.dataset.action = item.action;
    row.dataset.state = item.state;
    const [name, label] = describe(item);
    row.querySelector(".cmp-action").replaceChildren(...(name ? [icon(name)] : []), el("span", {}, label));
    row.querySelector(".cmp-action").title = t("Kliknutím změníš");
    row.setAttribute("aria-label", `${item.path}, ${t(STATES[item.state])}, ${label}`);
  }
}

export async function compareFolders({ left, right, only, settings, hidden, save, jobsBox, watch, refresh }) {
  const controls = {};
  const option = (name, label) => controls[name] = check(label, settings[name], e => { settings[name] = e.target.checked; save(); run(); });
  const filter = (name, label, on) => controls[name] = check(label, on, () => show());
  const onlyBox = check(t("Jen označené ({0})", only.length), only.length > 0, () => run());
  onlyBox.hidden = !only.length;
  const listNode = VirtualList.element(t("Výsledek porovnání"), true);
  const summary = el("div", { className: "cmp-summary" });
  summary.setAttribute("role", "status");
  const go = button(t("Provést"), () => execute(), { kind: "primary", title: "Ctrl+Enter" });
  const set = action => {
    for (const item of list.targets()) if (possible(item, action)) item.action = action;
    list.draw();
    summarize();
  };
  const dialog = openWindow(t("Porovnání složek"),
    el("p", { className: "muted small" }, t("Uprostřed vidíš, co se s kterým souborem stane. Kliknutím to změníš. Dokud nestiskneš Provést, nic se nezmění.")),
    el("div", { className: "btn-row" }, onlyBox, option("recursive", t("Včetně podsložek")), option("byContent", t("Podle obsahu")), option("ignoreTime", t("Ignorovat datum")),
      button(t("Porovnat znovu"), () => run(), { icon: "refresh-cw", title: "F5" })),
    el("div", { className: "btn-row" }, el("span", { className: "muted small" }, t("Ukázat:")), filter("same", t("Stejné"), false), filter("different", t("Rozdílné"), true), filter("single", t("Jen na jedné straně"), true)),
    el("div", { className: "cmp-row cmp-head" }, el("span"), el("span", {}, t("Název")), el("span", { className: "cmp-state" }, t("Rozdíl")),
      el("span", { className: "cmp-side", title: left }, `${t("Vlevo")}: ${last(left)}`), el("span", { className: "cmp-action" }, t("Co se stane")), el("span", { className: "cmp-side", title: right }, `${t("Vpravo")}: ${last(right)}`)),
    listNode,
    el("div", { className: "btn-row" }, el("span", { className: "muted small" }, t("S vybranými:")),
      button(t("Kopírovat doprava"), () => set("CopyToRight"), { icon: "arrow-right", title: "→" }), button(t("Kopírovat doleva"), () => set("CopyToLeft"), { icon: "arrow-left", title: "←" }),
      button(t("Nechat být"), () => set("None"), { title: t("Mezerník") }), button(t("Smazat vlevo"), () => set("DeleteLeft"), { icon: "trash-2" }), button(t("Smazat vpravo"), () => set("DeleteRight"), { icon: "trash-2" }),
      button(t("Porovnat obsah"), () => diff(), { icon: "file-diff", title: "Enter" })),
    el("div", { className: "cmp-foot" }, summary, go));
  // Průběh kopírování má být vidět i tady.
  const home = jobsBox.nextSibling;
  dialog.firstElementChild.insertBefore(jobsBox, dialog.querySelector(".cmp-foot"));

  const list = new CompareList(listNode, "cmp");
  const empty = el("p", { className: "cmp-empty", hidden: true });
  listNode.append(empty);
  let all = [];
  let current = null;
  let round = 0;
  let busy = false;
  let done = false;

  const drop = () => { if (current) api(`compare/${current.id}/close`, {}).catch(() => {}); current = null; };
  dialog.addEventListener("close", () => { round++; drop(); home.before(jobsBox); refresh(); });

  async function run() {
    const mine = ++round;
    drop();
    all = [];
    done = false;
    show();
    summary.textContent = t("Porovnávám…");
    try {
      const started = await api("compare", { left, right, recursive: settings.recursive, byContent: settings.byContent, ignoreTime: settings.ignoreTime, hidden, only: onlyBox.input.checked ? only : null });
      if (mine !== round) { api(`compare/${started.id}/close`, {}).catch(() => {}); return; }
      current = started;
      for (;;) {
        const result = await api("compare/" + started.id);
        if (mine !== round) return;
        if (!result.running) {
          all = result.items.map((item, index) => ({ ...item, index, action: suggested[item.state] ?? "None" }));
          done = true;
          show();
          return;
        }
        summary.textContent = `${t("Porovnávám…")} ${result.current ?? ""}`;
      }
    } catch (e) {
      if (mine === round) summary.textContent = t("Porovnání selhalo: ") + e.message;
    }
  }

  function show() {
    const on = name => controls[name].input.checked;
    list.items = all.filter(i => i.state === "Error" || (i.state === "Same" ? on("same") : i.state === "LeftOnly" || i.state === "RightOnly" ? on("single") : on("different")));
    list.marked.clear();
    list.drawn.clear();
    list.moveTo(0);
    empty.hidden = list.items.length > 0 || !done;
    empty.textContent = all.every(i => i.state === "Same") ? t("Složky jsou stejné, není co kopírovat.") : t("Rozdíly tu jsou, ale nahoře je máš skryté.");
    summarize();
  }

  // Provádí se jen to, co je vidět, stejně jako v desktopu.
  const plan = () => list.items.filter(i => i.action !== "None");

  function summarize() {
    const todo = plan();
    const n = action => todo.filter(i => i.action === action).length;
    const deleted = n("DeleteLeft") + n("DeleteRight");
    summary.textContent = t("Doprava {0} · doleva {1}", number(n("CopyToRight")), number(n("CopyToLeft"))) + (deleted ? t(" · smazat {0}", number(deleted)) : "")
      + t(" · stejných {0}", number(all.filter(i => i.state === "Same").length));
    go.disabled = busy || !todo.length;
    go.textContent = todo.length ? t("Provést ({0})", number(todo.length)) : t("Není co provést");
  }

  async function execute() {
    const todo = plan();
    if (busy || !todo.length || !current) return;
    const overwritten = todo.filter(i => i.action.startsWith("Copy") && i.left && i.right).length;
    const deleted = todo.filter(i => i.action.startsWith("Delete"));
    const permanent = deleted.some(i => !(i.action === "DeleteLeft" ? current.leftBin : current.rightBin));
    const lines = [];
    if (overwritten) lines.push(t("Přepíše se {0}.", count(overwritten, "soubor", "soubory", "souborů")));
    if (deleted.length) lines.push(permanent ? t("Smaže se {0}, a to natrvalo. Tohle nejde vrátit.", items(deleted.length)) : t("Do koše půjde {0}.", items(deleted.length)));
    const danger = permanent || overwritten > 0;
    const answer = await ask({
      title: t("Provést {0}?", count(todo.length, "akci", "akce", "akcí")), content: lines.map(l => el("p", {}, l)),
      buttons: [{ label: t("Provést"), value: "ok", kind: permanent ? "danger" : "primary", focus: !danger }, { label: t("Zrušit"), value: "", focus: danger }]
    });
    if (answer !== "ok") return;
    busy = true;
    go.disabled = true;
    try {
      await api(`compare/${current.id}/run`, { actions: Object.fromEntries(todo.map(i => [i.index, i.action])), permanent });
      await watch();
      if (dialog.open) await run();
    } catch (e) {
      toast(e.message);
    } finally {
      busy = false;
      summarize();
    }
  }

  function diff() {
    const item = list.targets()[0];
    if (!item || item.dir || !item.left || !item.right) return toast(t("Porovnat jde jen soubor, který je na obou stranách."));
    guard(() => openDiff(`compare/${current.id}/diff/${item.index}`, item.path, item.path));
  }

  listNode.addEventListener("click", e => {
    const cell = e.target.closest(".cmp-action");
    list.pick(e);
    if (!cell || e.shiftKey || e.ctrlKey || e.metaKey) return;
    const item = list.items[list.at(e)];
    const order = ["CopyToRight", "CopyToLeft", "None"].filter(a => possible(item, a));
    if (order.length) set(order[(order.indexOf(item.action) + 1) % order.length]);
  });
  listNode.addEventListener("dblclick", e => { if (list.at(e) >= 0 && !e.target.closest(".cmp-action")) diff(); });
  dialog.addEventListener("keydown", e => {
    const inList = e.target === listNode;
    const actions = { ArrowRight: "CopyToRight", ArrowLeft: "CopyToLeft", " ": "None" };
    if (e.key === "F5") run();
    else if (e.ctrlKey && e.key === "Enter") execute();
    else if (inList && list.navigate(e)) { /* hotovo */ }
    else if (inList && !e.ctrlKey && e.key in actions) set(actions[e.key]);
    else if (inList && e.key === "Enter") diff();
    else return;
    e.preventDefault();
  });
  listNode.focus();
  await run();
}

// ---------- soubory ----------

const [SAME, CHANGED, LEFT, RIGHT] = [0, 1, 2, 3];
const LONGEST = 5000;

class DiffList extends VirtualList {
  canMark() { return false; }

  create(i) {
    const [kind, leftNumber, left, rightNumber, right] = this.items[i];
    const other = kind === SAME ? right ?? left : right;
    const cell = (text, side) => el("span", { className: "diff-text " + side + (text === null ? " none" : "") }, el("span", {}, (text ?? "").slice(0, LONGEST)));
    const row = el("div", { className: "diff-row" }, el("span", { className: "diff-number" }, leftNumber ?? ""), cell(left, "left"), el("span", { className: "diff-number" }, rightNumber ?? ""), cell(other, "right"));
    row.dataset.kind = ["same", "changed", "left", "right"][kind];
    row.setAttribute("aria-label", kind === SAME ? left || t("prázdný řádek") : [left !== null && `${t("Vlevo")}: ${left}`, other !== null && `${t("Vpravo")}: ${other}`].filter(Boolean).join("; "));
    return row;
  }

  /** Obě strany se posouvají do stran společně. */
  fit() {
    const longest = this.items.reduce((max, r) => Math.max(max, width(r[2]), width(r[4])), 0);
    const cell = this.rows.querySelector(".diff-text");
    const letter = this.list.querySelector(".diff-measure").getBoundingClientRect().width / 10;
    const extra = cell ? Math.max(0, longest * letter + 24 - cell.clientWidth) : 0;
    this.rows.style.width = `${this.list.clientWidth + extra}px`;
    this.slide();
  }

  slide() {
    this.rows.style.setProperty("--view", `${this.list.clientWidth}px`);
    this.rows.style.setProperty("--x", `${this.list.scrollLeft}px`);
  }
}
const width = text => text ? Math.min(LONGEST, text.length) + 3 * (text.slice(0, LONGEST).split("\t").length - 1) : 0;

export async function openDiff(url, leftName, rightName) {
  const load = space => api(`${url}${url.includes("?") ? "&" : "?"}space=${space}`);
  const first = await load(false);
  if (!first.text) {
    const position = first.firstDifference;
    await ask({
      title: t("Porovnání souborů"),
      content: [el("p", {}, `${leftName} (${size(first.leftSize)})`), el("p", {}, `${rightName} (${size(first.rightSize)})`),
        el("p", {}, position === null ? t("Soubory jsou bajt po bajtu stejné.") : t("Soubory se liší. První rozdíl je na pozici {0} (0x{1}).", number(position), position.toString(16).toUpperCase()))],
      buttons: [{ label: t("Zavřít"), value: "", focus: true }]
    });
    return;
  }
  const listNode = VirtualList.element(t("Porovnání souborů"), false);
  listNode.classList.add("diff-list");
  const measure = el("span", { className: "diff-measure" }, "0000000000");
  measure.setAttribute("aria-hidden", "true");
  listNode.append(measure);
  const summary = el("strong");
  summary.setAttribute("role", "status");
  const spaces = check(t("Ignorovat mezery"), false, () => guard(async () => { summary.textContent = t("Porovnávám…"); show(await load(spaces.input.checked)); }));
  const dialog = openWindow(t("Porovnání souborů"),
    el("div", { className: "btn-row" }, summary, spaces, button(t("Předchozí rozdíl"), () => jump(-1), { icon: "arrow-up", title: "Shift+F3" }), button(t("Další rozdíl"), () => jump(1), { icon: "arrow-down", title: "F3" })),
    el("div", { className: "cmp-paths" }, el("span", { title: leftName }, leftName), el("span", { title: rightName }, rightName)), listNode);
  const list = new DiffList(listNode, "diff");
  let blocks = [];

  function show(result) {
    list.items = result.rows;
    blocks = result.rows.flatMap((r, i) => r[0] !== SAME && (i === 0 || result.rows[i - 1][0] === SAME) ? [i] : []);
    summary.textContent = blocks.length ? count(blocks.length, "rozdíl", "rozdíly", "rozdílů") : t("Soubory jsou stejné");
    list.drawn.clear();
    list.moveTo(blocks[0] ?? 0);
    list.fit();
    center();
  }
  const center = () => { listNode.scrollTop = list.cursor * list.height - listNode.clientHeight / 3; };
  function jump(direction) {
    const next = direction > 0 ? blocks.find(b => b > list.cursor) : blocks.findLast(b => b < list.cursor);
    if (next === undefined) return;
    list.step(next);
    center();
  }

  listNode.addEventListener("scroll", () => list.slide(), { passive: true });
  new ResizeObserver(() => list.fit()).observe(listNode);
  listNode.addEventListener("click", e => { if (list.at(e) >= 0) list.step(list.at(e)); });
  dialog.addEventListener("keydown", e => {
    if (e.key === "F3") jump(e.shiftKey ? -1 : 1);
    else if (e.target === listNode && list.navigate(e)) { /* hotovo */ }
    else return;
    e.preventDefault();
  });
  show(first);
  listNode.focus();
}

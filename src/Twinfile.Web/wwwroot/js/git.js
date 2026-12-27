// Git nad otevřenou složkou: nabídka pod panelem a okno se změnami, historií a větvemi. Stejná pravidla jako v desktopu.
import { VirtualList, api, ask, button, check, collator, count, el, guard, icon, items, number, openWindow, t, time, toast } from "./ui.js";
import { openDiff } from "./compare.js";
import { openMenu } from "./menu.js";

const STATES = { Untracked: ["?", "nový"], Added: ["A", "přidaný"], Modified: ["M", "změněný"], Deleted: ["D", "smazaný"], Renamed: ["R", "přejmenovaný"], Conflicted: ["!", "konflikt"] };
export const stateName = state => t(STATES[state][1]);
const query = values => new URLSearchParams(Object.entries(values).filter(([, v]) => v !== null && v !== undefined));
const lastName = path => path.split(/[\\/]/).filter(Boolean).at(-1) ?? path;
const moved = file => file.oldPath ? `${file.oldPath} → ${file.path}` : file.path;

/** Písmeno se stavem souboru do seznamu; složka se změnami má tečku. */
export function stateMark(state, dir) {
  const mark = el("span", { className: "git-mark", title: stateName(state) }, dir && state === "Modified" ? "•" : STATES[state][0]);
  mark.dataset.state = state;
  mark.setAttribute("aria-hidden", "true");
  return mark;
}

/** Větev a počty do tlačítka pod panelem. */
export function gitLabel(git) {
  const branch = git.branch === "(detached)" ? t("mimo větev") : git.branch;
  const changes = git.changed ? count(git.changed, "změna", "změny", "změn") : t("beze změn");
  return {
    content: [icon("git-branch"), el("span", { className: "git-name" }, branch), ...(git.ahead ? [icon("arrow-up"), number(git.ahead)] : []), ...(git.behind ? [icon("arrow-down"), number(git.behind)] : []), el("span", { className: "muted" }, changes)],
    text: [`Git: ${branch}`, git.ahead && t("k odeslání {0}", number(git.ahead)), git.behind && t("ke stažení {0}", number(git.behind)), changes].filter(Boolean).join(", ")
  };
}

/** Rozepsaný popis přežije zavření okna. */
const drafts = new Map();

/**
 * @param git stav repozitáře z panelu
 * @param done zavolá se po každé změně; dostane kořen repozitáře
 * @param watch sleduje úlohy a počká na jejich konec
 */
export async function gitMenu(opener, git, { done, watch }) {
  const { branches, stash, merging, rebasing } = await api("git/branches?" + query({ root: git.root }));
  const run = (action, branch) => runGit(git.root, { action, branch: branch?.name, remote: branch?.remote ?? false }, { done, watch });
  const show = page => () => guard(() => gitWindow(git.root, page, { done, watch }));
  const others = rebasing ? [] : branches.filter(b => !b.current && !b.remote).slice(0, 6);
  const box = opener.getBoundingClientRect();
  openMenu("Git", [
    { label: t("Změny a commit…"), icon: "file-diff", detail: git.changed ? number(git.changed) : "", run: show("changes") },
    { label: t("Historie"), icon: "history", run: show("history") },
    { label: t("Větve, sloučení a rebase…"), icon: "git-branch", run: show("branches") },
    ...(others.length ? ["-", { heading: t("Přepnout větev") }, ...others.map(b => ({ label: b.name, run: () => run("switch", b) }))] : []),
    "-",
    { label: t("Zjistit novinky (fetch)"), icon: "refresh-cw", run: () => run("fetch") },
    { label: t("Stáhnout (pull)"), icon: "arrow-down", detail: git.behind ? number(git.behind) : "", run: () => run("pull") },
    { label: t("Odeslat (push)"), icon: "arrow-up", detail: git.ahead ? number(git.ahead) : "", run: () => run("push") },
    "-",
    { label: t("Odložit změny"), icon: "archive", disabled: !git.changed, run: () => run("stash") },
    { label: t("Vrátit odložené změny"), disabled: !stash, run: () => run("pop") },
    ...(merging ? [{ label: t("Zrušit slučování…"), icon: "x", run: () => guard(() => abortMerge(run)) }] : []),
    ...(rebasing ? [{ label: t("Pokračovat v rebase…"), icon: "arrow-right", run: () => guard(() => continueRebase(git.root, run)) }, { label: t("Zrušit rebase…"), icon: "x", run: () => guard(() => abortRebase(run)) }] : [])
  ], box.left, box.top, true);
}

async function abortMerge(run) {
  const answer = await ask({
    title: t("Zrušit slučování"), content: [el("p", {}, t("Vrátit se do stavu před slučováním? Rozpracované řešení konfliktů se zahodí."))],
    buttons: [{ label: t("Zrušit slučování"), value: "ok", kind: "danger" }, { label: t("Nechat být"), value: "", focus: true }]
  });
  if (answer === "ok") await run("abort");
}

async function continueRebase(root, run) {
  const { changes } = await api("git/changes?" + query({ root }));
  const conflicts = changes.filter(c => c.state === "Conflicted");
  const answer = !conflicts.length ? "ok" : await ask({
    title: t("Pokračovat v rebase"),
    content: [el("p", {}, t("Tyto soubory měly konflikt a použijí se tak, jak teď jsou:")), el("ul", { className: "git-conflicts" }, ...conflicts.map(c => el("li", {}, c.path)))],
    buttons: [{ label: t("Pokračovat"), value: "ok", kind: "primary" }, { label: t("Zrušit"), value: "", focus: true }]
  });
  if (answer === "ok") await run("rebaseContinue");
}

async function abortRebase(run) {
  const answer = await ask({
    title: t("Zrušit rebase"), content: [el("p", {}, t("Vrátit větev do stavu před rebase? Rozpracované řešení konfliktů se zahodí."))],
    buttons: [{ label: t("Zrušit rebase"), value: "ok", kind: "danger" }, { label: t("Nechat být"), value: "", focus: true }]
  });
  if (answer === "ok") await run("rebaseAbort");
}

function runGit(root, command, { done, watch }) {
  return guard(async () => {
    await api("git/run", { root, ...command });
    await watch();
    await done(root);
  });
}

// ---------- seznamy ----------

/** Zaškrtnutí je označení řádku; obyčejný klik ho na rozdíl od seznamu souborů nezruší. */
class ChangeList extends VirtualList {
  key(item) { return item.path; }
  mark() { }
  changed() { this.onchange?.(); }

  create(i) {
    const item = this.items[i];
    const row = el("div", { className: "git-change" }, el("span", { className: "ex-icon" }, el("span", { className: "git-check" }, icon("check"))),
      el("span", { className: "git-state" }, stateName(item.state)), el("span", { className: "ex-name", title: moved(item) }, moved(item)));
    row.querySelector(".git-state").dataset.state = item.state;
    row.setAttribute("aria-label", `${moved(item)}, ${stateName(item.state)}`);
    return row;
  }

  click(e) {
    const index = this.at(e);
    if (index < 0) return false;
    const again = index === this.cursor;
    const box = e.target.closest(".ex-icon");
    if (box || e.ctrlKey || e.metaKey) this.toggle(index);
    this.cursor = this.anchor = index;
    this.draw();
    return again && !box;
  }
}

class FileList extends VirtualList {
  canMark() { return false; }

  create(i) {
    const item = this.items[i];
    const row = el("div", { className: "git-file" }, el("span", { className: "git-state" }, stateName(item.state)), el("span", { className: "ex-name", title: moved(item) }, moved(item)));
    row.firstChild.dataset.state = item.state;
    row.setAttribute("aria-label", `${moved(item)}, ${stateName(item.state)}`);
    return row;
  }
}

class BranchList extends VirtualList {
  canMark() { return false; }

  create(i) {
    const item = this.items[i];
    const row = el("div", { className: "git-branch-row" }, el("span", { className: "ex-icon" }, ...(item.current ? [icon("check")] : [])), el("span", { className: "ex-name", title: item.name }, item.name),
      el("span", { className: "muted" }, item.current ? t("aktuální") : item.remote ? t("jen na serveru") : ""));
    row.setAttribute("aria-label", [item.name, item.current && t("aktuální"), item.remote && t("jen na serveru")].filter(Boolean).join(", "));
    return row;
  }
}

/** Víc souběžných větví by nenechalo místo na popis. */
const MAX_COLUMNS = 14;
const STEP = 14;
const COLORS = 7;

class HistoryList extends VirtualList {
  canMark() { return false; }

  show(rows) {
    this.items = rows;
    const columns = Math.min(MAX_COLUMNS, rows.reduce((max, r) => r.lines.reduce((m, l) => Math.max(m, l.from + 1, l.to + 1), max), 1));
    this.rows.style.setProperty("--graph", `${10 + columns * STEP}px`);
    this.drawn.clear();
    this.moveTo(0);
  }

  graph({ column, color, lines, commit }) {
    const ns = "http://www.w3.org/2000/svg";
    const svg = document.createElementNS(ns, "svg");
    svg.setAttribute("class", "git-graph");
    svg.setAttribute("aria-hidden", "true");
    const x = c => 10 + c * STEP;
    const middle = this.height / 2;
    const add = (name, attributes, number) => {
      const node = document.createElementNS(ns, name);
      for (const [k, v] of Object.entries(attributes)) node.setAttribute(k, v);
      node.style.setProperty("--line", `var(--graph-${number % COLORS})`);
      svg.append(node);
      return node;
    };
    for (const line of lines) {
      const [from, to, top, bottom] = [x(line.from), x(line.to), line.upper ? 0 : middle, line.upper ? middle : this.height];
      const half = (top + bottom) / 2;
      add("path", { d: from === to ? `M${from} ${top}V${bottom}` : `M${from} ${top}C${from} ${half} ${to} ${half} ${to} ${bottom}` }, line.color);
    }
    add("circle", { cx: x(column), cy: middle, r: 3.6, class: commit.parents.length > 1 ? "merge" : "" }, color);
    return svg;
  }

  create(i) {
    const item = this.items[i];
    const { commit } = item;
    const refs = commit.refs.map(name => {
      const chip = el("span", { className: "git-ref", title: name }, name);
      chip.style.setProperty("--line", `var(--graph-${item.color % COLORS})`);
      return chip;
    });
    const row = el("div", { className: "git-commit" }, this.graph(item), el("span", { className: "git-subject", title: commit.subject }, ...refs, el("span", {}, commit.subject)),
      el("span", { className: "git-author", title: commit.author }, commit.author), el("span", { className: "git-time" }, time(commit.timeUtc)), el("code", { className: "git-id" }, commit.shortId));
    row.setAttribute("aria-label", [commit.subject, ...commit.refs, commit.author, time(commit.timeUtc), commit.shortId].join(", "));
    return row;
  }
}

/** Otevření řádku: dvojklik, na dotyku druhé ťuknutí. */
function opens(list, action, click = e => { const i = list.at(e); if (i < 0) return false; const again = i === list.cursor; list.step(i); return again; }) {
  list.list.addEventListener("click", e => { if (click(e) && matchMedia("(pointer: coarse)").matches) action(); });
  list.list.addEventListener("dblclick", e => { if (list.at(e) >= 0 && !e.target.closest(".git-change .ex-icon")) action(); });
}

// ---------- okno ----------

export async function gitWindow(root, page, { done, watch }) {
  const pages = { changes: changesPage(), history: historyPage(), branches: branchesPage() };
  const tabs = el("div", { className: "tabs" }, ...Object.entries(pages).map(([name, p]) => {
    const tab = el("button", { type: "button", id: "git-tab-" + name, onclick: () => open(name) }, p.label);
    tab.dataset.page = name;
    tab.setAttribute("role", "tab");
    tab.setAttribute("aria-controls", "git-" + name);
    p.node.id = "git-" + name;
    p.node.setAttribute("role", "tabpanel");
    p.node.setAttribute("aria-labelledby", tab.id);
    return tab;
  }));
  tabs.setAttribute("role", "tablist");
  tabs.setAttribute("aria-label", "Git");
  tabs.addEventListener("keydown", e => {
    const names = Object.keys(pages);
    const at = names.indexOf(e.target.dataset.page);
    const next = { ArrowRight: (at + 1) % names.length, ArrowLeft: (at + names.length - 1) % names.length, Home: 0, End: names.length - 1 }[e.key];
    if (next === undefined) return;
    e.preventDefault();
    open(names[next], true);
  });
  const dialog = openWindow("Git – " + lastName(root), tabs, ...Object.values(pages).map(p => p.node));
  dialog.classList.add("git-window");
  open(page);

  /** Každá stránka se načte, až když ji někdo otevře. */
  function open(name, keepFocus) {
    for (const tab of tabs.children) {
      const active = tab.dataset.page === name;
      tab.setAttribute("aria-selected", String(active));
      tab.tabIndex = active ? 0 : -1;
      pages[tab.dataset.page].node.hidden = !active;
      if (active && keepFocus) tab.focus();
    }
    const current = pages[name];
    if (!keepFocus) current.focus();
    if (!current.loaded) {
      current.loaded = true;
      guard(current.load);
    }
  }

  function leave(command) {
    dialog.close();
    return runGit(root, command, { done, watch });
  }

  function changesPage() {
    const list = new ChangeList(VirtualList.element(t("Změny"), true), "git-changes");
    list.list.classList.add("git-changes");
    const all = check(" ", false, () => {
      if (all.input.checked) for (const i of list.items) list.marked.add(i.path);
      else list.marked.clear();
      list.draw();
    });
    const message = el("textarea", { rows: 3, value: drafts.get(root) ?? "", placeholder: t("Popis změn"), oninput: () => { drafts.set(root, message.value); update(); } });
    message.setAttribute("aria-label", t("Popis změn"));
    const discardButton = button(t("Zahodit vybrané…"), () => guard(() => discard(chosen())), { icon: "trash-2" });
    const diffButton = button(t("Ukázat rozdíl"), () => diff(), { icon: "file-diff", title: "Enter" });
    const pushButton = button(t("Commit a odeslat"), () => commit(true), { kind: "" });
    const commitButton = button(t("Commit"), () => commit(false), { kind: "primary", title: "Ctrl+Enter" });
    const node = el("div", { className: "git-page" }, all, list.list, message,
      el("div", { className: "git-foot" }, el("div", { className: "btn-row" }, diffButton, discardButton), el("div", { className: "btn-row" }, pushButton, commitButton)));
    let busy = false;
    let bin = false;
    let ready = false;
    const chosen = () => list.items.filter(i => list.marked.has(i.path));
    list.onchange = update;

    function update() {
      const n = chosen().length;
      all.input.checked = n > 0 && n === list.items.length;
      all.input.indeterminate = n > 0 && n < list.items.length;
      all.input.disabled = !list.items.length;
      all.lastChild.data = !ready ? t("Načítám…") : list.items.length ? t("Vybráno {0} z {1}", number(n), number(list.items.length)) : t("Nic se nezměnilo.");
      diffButton.disabled = !list.items.length;
      discardButton.disabled = busy || !n;
      commitButton.disabled = pushButton.disabled = busy || !n || !message.value.trim();
    }

    async function load(unchosen = new Set()) {
      const result = await api("git/changes?" + query({ root }));
      bin = result.bin;
      ready = true;
      list.items = result.changes.sort((a, b) => collator.compare(a.path, b.path));
      // Konflikt se musí nejdřív vyřešit, proto se sám nezaškrtne.
      list.marked = new Set(list.items.filter(i => i.state !== "Conflicted" && !unchosen.has(i.path)).map(i => i.path));
      list.drawn.clear();
      list.moveTo(list.cursor);
      update();
    }

    async function commit(push) {
      if (commitButton.disabled) return;
      busy = true;
      update();
      try {
        await api("git/commit", { root, paths: chosen().map(i => i.path), message: message.value });
        drafts.delete(root);
        if (push) return await leave({ action: "push" });
        dialog.close();
        toast(t("Commit je hotový."));
        await done(root);
      } catch (e) {
        toast(e.message);
      } finally {
        busy = false;
        update();
      }
    }

    async function discard(files) {
      if (busy || !files.length) return;
      const answer = await ask({
        title: t("Zahodit změny"),
        content: [el("p", {}, files.length === 1 ? t("Zahodit změny v souboru „{0}“?", files[0].path) : t("Zahodit změny v {0}?", items(files.length))),
          el("p", {}, bin ? t("Současná podoba souborů skončí v koši.") : t("Tohle nejde vrátit."))],
        buttons: [{ label: t("Zahodit"), value: "ok", kind: "danger" }, { label: t("Zrušit"), value: "", focus: true }]
      });
      if (answer !== "ok") return;
      busy = true;
      update();
      const unchosen = new Set(list.items.filter(i => !list.marked.has(i.path)).map(i => i.path));
      try {
        await api("git/discard", { root, paths: files.map(i => i.path), permanent: !bin });
      } finally {
        busy = false;
        await load(unchosen);
        await done(root);
      }
    }

    function diff() {
      const file = list.items[list.cursor];
      if (!file) return;
      if (file.path.endsWith("/")) return toast(t("Je to nová složka, není s čím ji porovnat."));
      guard(() => openDiff("git/diff?" + query({ root, path: file.path }), t("{0} v posledním commitu", file.oldPath ?? file.path), file.path));
    }

    opens(list, diff, e => list.click(e));
    list.list.addEventListener("keydown", e => {
      if (list.navigate(e)) { /* hotovo */ }
      else if (e.key === " ") { list.toggle(list.cursor); list.draw(); }
      else if (e.key === "Enter" && !e.ctrlKey) diff();
      else if (e.key === "Delete") guard(() => discard(list.items.slice(list.cursor, list.cursor + 1)));
      else return;
      e.preventDefault();
    });
    node.addEventListener("keydown", e => { if (e.ctrlKey && e.key === "Enter") { e.preventDefault(); commit(false); } });
    update();
    return { label: t("Změny"), node, load, focus: () => message.focus() };
  }

  function historyPage() {
    const list = new HistoryList(VirtualList.element(t("Historie"), false), "git-history");
    const files = new FileList(VirtualList.element(t("Soubory v commitu"), false), "git-files");
    const message = el("pre", { className: "git-message", tabIndex: 0 });
    message.setAttribute("aria-label", t("Popis commitu"));
    const node = el("div", { className: "git-page" }, list.list, el("div", { className: "git-detail" }, message, files.list));
    let shown = null;
    let timer;
    let request = 0;

    function select() {
      const commit = list.items[list.cursor]?.commit;
      if (!commit || commit === shown?.commit) return;
      const mine = ++request;
      clearTimeout(timer);
      // Při držení šipky se neptat na každý řádek.
      timer = setTimeout(() => guard(async () => {
        const result = await api("git/show?" + query({ root, id: commit.id, parent: commit.parents[0] }));
        if (mine !== request) return;
        shown = { commit };
        message.textContent = result.message;
        message.scrollTop = 0;
        files.items = result.files;
        files.drawn.clear();
        files.moveTo(0);
      }), 120);
    }

    function diff() {
      const file = files.items[files.cursor];
      if (!file || !shown) return;
      const { id, shortId, parents } = shown.commit;
      guard(() => openDiff("git/diff?" + query({ root, path: file.path, old: file.oldPath, id, parent: parents[0] }),
        t("{0} před commitem {1}", file.oldPath ?? file.path, shortId), t("{0} v commitu {1}", file.path, shortId)));
    }

    list.changed = select;
    opens(list, () => files.list.focus());
    opens(files, diff);
    list.list.addEventListener("keydown", e => { if (list.navigate(e)) e.preventDefault(); });
    files.list.addEventListener("keydown", e => {
      if (e.key === "Enter") diff();
      else if (!files.navigate(e)) return;
      e.preventDefault();
    });
    return { label: t("Historie"), node, load: async () => list.show(await api("git/log?" + query({ root }))), focus: () => list.list.focus() };
  }

  function branchesPage() {
    const list = new BranchList(VirtualList.element(t("Větve"), false), "git-branches");
    const filter = el("input", { type: "search", placeholder: t("Hledat větev"), spellcheck: false, autocomplete: "off", oninput: () => show() });
    filter.setAttribute("aria-label", t("Hledat větev"));
    const switchButton = button(t("Přepnout"), () => change("switch"), { kind: "primary", title: "Enter" });
    const mergeButton = button(t("Sloučit do aktuální větve"), () => change("merge"));
    const rebaseButton = button(t("Rebase na tuto větev"), () => guard(rebase));
    const deleteButton = button(t("Smazat větev"), () => guard(remove), { icon: "trash-2" });
    const node = el("div", { className: "git-page" }, el("div", { className: "git-foot" }, filter, button(t("Nová větev…"), () => guard(create), { icon: "plus" })), list.list,
      el("div", { className: "git-foot" }, el("div", { className: "btn-row" }, mergeButton, rebaseButton, deleteButton), switchButton));
    let all = [];
    let merging = false;
    let rebasing = false;
    const current = () => list.items[list.cursor];

    function show() {
      const text = filter.value.trim().toLowerCase();
      list.items = all.filter(b => b.name.toLowerCase().includes(text));
      list.drawn.clear();
      list.moveTo(0);
    }

    list.changed = () => {
      const branch = current();
      const none = !branch || branch.current;
      switchButton.disabled = none || rebasing;
      mergeButton.disabled = rebaseButton.disabled = none || merging || rebasing;
      deleteButton.disabled = none || branch.remote;
    };

    function change(action) {
      const branch = current();
      if (branch && !branch.current && !rebasing) leave({ action, branch: branch.name, remote: branch.remote });
    }

    async function create() {
      const input = el("input", { type: "text", required: true, autofocus: true, spellcheck: false });
      const answer = await ask({ title: t("Nová větev"), content: [el("label", { className: "field" }, t("Jméno větve"), input)],
        buttons: [{ label: t("Vytvořit"), value: "ok", kind: "primary", checks: true }, { label: t("Zrušit"), value: "" }] });
      if (answer === "ok") await leave({ action: "create", branch: input.value });
    }

    async function rebase() {
      const { name, remote } = current();
      const { pushed } = await api("git/rebase?" + query({ root, branch: name, remote }));
      const answer = await ask({
        title: t("Rebase"),
        content: [el("p", {}, t("Přehrát commity aktuální větve nad „{0}“? Dostanou nová čísla.", name)),
          ...(pushed ? [el("p", {}, t("Část z nich už je na serveru, takže po rebase neprojde obyčejné odeslání a ostatním se historie rozejde."))] : [])],
        buttons: [{ label: t("Rebase"), value: "ok", kind: pushed ? "danger" : "primary", focus: !pushed }, { label: t("Zrušit"), value: "", focus: pushed }]
      });
      if (answer === "ok") await leave({ action: "rebase", branch: name, remote });
    }

    async function remove() {
      const { name } = current();
      const { merged } = await api("git/merged?" + query({ root, branch: name }));
      const answer = await ask({
        title: t("Smazat větev"),
        content: [el("p", {}, merged ? t("Smazat větev „{0}“? Její commity už jsou v aktuální větvi, takže se nic neztratí.", name)
          : t("Smazat větev „{0}“? Má commity, které v aktuální větvi nejsou, a můžeš o ně přijít.", name))],
        buttons: [{ label: t("Smazat"), value: "ok", kind: "danger" }, { label: t("Zrušit"), value: "", focus: true }]
      });
      if (answer === "ok") await leave({ action: "delete", branch: name });
    }

    opens(list, () => change("switch"));
    list.list.addEventListener("keydown", e => {
      if (e.key === "Enter") change("switch");
      else if (!list.navigate(e)) return;
      e.preventDefault();
    });
    filter.addEventListener("keydown", e => {
      if (e.key === "Enter" || e.key === "ArrowDown") { e.preventDefault(); list.list.focus(); }
    });
    list.changed();
    return {
      label: t("Větve"), node, focus: () => filter.focus(),
      load: async () => { ({ branches: all, merging, rebasing } = await api("git/branches?" + query({ root }))); show(); }
    };
  }
}

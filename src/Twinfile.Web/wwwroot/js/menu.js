// Nabídky: pod tlačítkem nebo u myši.
import { el, icon } from "./ui.js";

/** Položka: { label, icon, detail, title, checked, disabled, run }, { heading } nebo "-" pro čáru. */
function fill(menu, entries) {
  menu.replaceChildren(...entries.map(entry => {
    if (entry === "-") return el("hr");
    if (entry.heading) return el("div", { className: "ex-menu-heading muted small" }, entry.heading);
    const row = el("button", { type: "button", tabIndex: -1, title: entry.title ?? "", disabled: !!entry.disabled },
      entry.icon || entry.checked ? icon(entry.checked ? "check" : entry.icon) : el("span"), el("span", {}, entry.label), el("span", { className: "muted small" }, entry.detail ?? ""));
    row.setAttribute("role", entry.checked === undefined ? "menuitem" : "menuitemcheckbox");
    if (entry.checked !== undefined) row.setAttribute("aria-checked", String(entry.checked));
    row.addEventListener("click", () => { menu.hidePopover(); entry.run(); });
    return row;
  }));
}

function create(label) {
  const menu = el("div", { className: "ex-menu", popover: "auto" });
  menu.setAttribute("role", "menu");
  menu.setAttribute("aria-label", label);
  menu.addEventListener("contextmenu", e => e.preventDefault());
  menu.addEventListener("keydown", e => {
    const rows = [...menu.querySelectorAll("button:not(:disabled)")];
    const at = rows.indexOf(document.activeElement);
    const next = { ArrowDown: (at + 1) % rows.length, ArrowUp: (at - 1 + rows.length) % rows.length, Home: 0, End: rows.length - 1 }[e.key];
    if (e.key === "Tab") menu.hidePopover();
    // Klávesy nabídky nesmí zároveň ovládat seznam nebo strom pod ní.
    e.stopPropagation();
    if (next === undefined) return;
    e.preventDefault();
    rows[next]?.focus();
  });
  return menu;
}

/** Umístí nabídku tak, aby se vešla do okna. */
function place(menu, x, y, above) {
  if (above) y -= menu.offsetHeight + 4;
  menu.style.left = `${Math.max(4, Math.min(x, innerWidth - menu.offsetWidth - 4))}px`;
  menu.style.top = `${Math.max(4, Math.min(y, innerHeight - menu.offsetHeight - 4))}px`;
  menu.querySelector("button:not(:disabled)")?.focus();
}

/** Nabídka tlačítka. Obsah se skládá při každém otevření znovu. */
export function attachMenu(opener, label, entries) {
  const menu = create(label);
  opener.closest("section").append(menu);
  opener.popoverTargetElement = menu;
  menu.addEventListener("beforetoggle", e => { if (e.newState === "open") fill(menu, entries()); });
  menu.addEventListener("toggle", e => {
    const open = e.newState === "open";
    opener.setAttribute("aria-expanded", String(open));
    const box = opener.getBoundingClientRect();
    if (open) place(menu, box.left, box.bottom + 4);
  });
}

/** Nabídka u myši nebo u prvku; s above se otevře nad ním. */
export function openMenu(label, entries, x, y, above) {
  const menu = create(label);
  fill(menu, entries);
  document.body.append(menu);
  menu.addEventListener("toggle", e => { if (e.newState === "closed") menu.remove(); });
  menu.showPopover();
  place(menu, x, y, above);
}

// Strom složek. Podsložky se načítají až při rozbalení.
import { el, guard, icon, t } from "./ui.js";

const trim = path => path.replace(/[\\/]+$/, "").toLowerCase();

export class Tree {
  /** open(místo) otevře složku, load(cesta) vrátí podsložky, menu(místo, x, y) ukáže nabídku. */
  constructor(node, { open, load, menu }) {
    Object.assign(this, { node, open, load, menu });
    this.places = new WeakMap();
    node.setAttribute("role", "tree");
    node.setAttribute("aria-label", t("Strom složek"));
    node.addEventListener("click", e => {
      const item = e.target.closest("[role=treeitem]");
      if (!item) return;
      this.focusable(item);
      const more = e.target.closest(".tree-more");
      if (more) {
        const box = more.getBoundingClientRect();
        this.menu(this.places.get(item), box.left, box.bottom);
      } else if (e.target.closest(".tree-toggle") || !item.dataset.path) guard(() => this.expand(item, item.getAttribute("aria-expanded") !== "true"));
      else this.open(this.places.get(item));
    });
    node.addEventListener("contextmenu", e => {
      const item = e.target.closest("[role=treeitem]");
      if (!item) return;
      e.preventDefault();
      this.focusable(item);
      const box = item.firstElementChild.getBoundingClientRect();
      // Z klávesnice nemá událost polohu myši.
      const mouse = e.button === 2;
      this.menu(this.places.get(item), mouse ? e.clientX : box.left + 24, mouse ? e.clientY : box.bottom);
    });
    node.addEventListener("keydown", e => this.key(e));
  }

  /** Překreslí skupiny. Co ve stromu už je, zůstane i s rozbalenými podsložkami. */
  show(groups) {
    const focused = this.node.contains(document.activeElement);
    const old = new Map([...this.node.children].map(i => [i.dataset.group, i]));
    this.node.replaceChildren(...groups.map(group => {
      let item = old.get(group.id);
      if (!item) {
        item = this.item({ ...group, icon: "folder" }, 1);
        item.dataset.group = group.id;
        item.dataset.loaded = "1";
        item.setAttribute("aria-expanded", "true");
      }
      this.places.set(item, group);
      const box = item.lastElementChild;
      const known = new Map([...box.children].map(i => [i.dataset.path + "\n" + i.getAttribute("aria-label"), i]));
      box.replaceChildren(...group.items.map(place => {
        const child = known.get(place.path + "\n" + place.name) ?? this.item(place, 2);
        this.places.set(child, place);
        return child;
      }));
      return item;
    }));
    const current = this.node.querySelector("[tabindex='0']") ?? this.node.firstElementChild;
    this.focusable(current, focused);
  }

  item(folder, level) {
    const label = el("div", { className: "tree-label", title: folder.path ?? folder.name }, el("span", { className: "tree-toggle" }, icon("chevron-right")), icon(folder.icon ?? "folder"), el("span", {}, folder.name));
    // Pro klávesnici a čtečku je stejná nabídka pod klávesou Menu nebo Shift+F10.
    if (folder.path || folder.menu) label.append(el("span", { className: "tree-more", title: t("Další možnosti") }, icon("ellipsis")));
    label.style.setProperty("--level", level - 1);
    const group = el("div");
    group.setAttribute("role", "group");
    const item = el("div", { tabIndex: -1 }, label, group);
    item.setAttribute("role", "treeitem");
    item.setAttribute("aria-level", level);
    item.setAttribute("aria-label", folder.name);
    item.setAttribute("aria-expanded", "false");
    if (folder.path) item.dataset.path = folder.path;
    this.places.set(item, folder);
    return item;
  }

  focusable(item, focus = false) {
    this.node.querySelector("[tabindex='0']")?.setAttribute("tabindex", "-1");
    item.tabIndex = 0;
    if (focus) {
      item.focus({ preventScroll: true });
      item.querySelector(".tree-label > span:nth-of-type(2)").scrollIntoView({ block: "nearest", inline: "nearest" });
    }
  }

  async expand(item, open) {
    if (open && !item.dataset.loaded) {
      item.setAttribute("aria-busy", "true");
      try {
        const { prepare } = this.places.get(item);
        if (prepare && !await prepare()) return;
        const folders = await this.load(item.dataset.path);
        if (!folders) return;
        const level = Number(item.getAttribute("aria-level")) + 1;
        // Mezitím mohl podsložky načíst druhý požadavek.
        item.querySelector(":scope > [role=group]").replaceChildren(...folders.map(f => this.item(f, level)));
        item.dataset.loaded = "1";
        if (!folders.length) item.removeAttribute("aria-expanded");
      } finally {
        item.removeAttribute("aria-busy");
      }
    }
    if (item.hasAttribute("aria-expanded")) item.setAttribute("aria-expanded", String(open));
    // Příště se načte znovu, mezitím mohla složka přibýt.
    if (!open && item.dataset.path) delete item.dataset.loaded;
  }

  /** Zvýrazní složku, pokud už ve stromu je. */
  mark(path) {
    // Uvnitř archivu se zvýrazní soubor archivu, na serveru celá cesta.
    const targets = [trim(path), trim(path.split("|")[0])];
    for (const item of this.node.querySelectorAll("[data-path]")) {
      if (targets.includes(trim(item.dataset.path))) item.setAttribute("aria-current", "true");
      else item.removeAttribute("aria-current");
    }
  }

  key(e) {
    const item = e.target.closest("[role=treeitem]");
    if (!item || e.ctrlKey || e.altKey || e.metaKey) return;
    const visible = [...this.node.querySelectorAll("[role=treeitem]")].filter(i => !i.parentElement.closest("[role=treeitem]:not([aria-expanded=true])"));
    const at = visible.indexOf(item);
    const expanded = item.getAttribute("aria-expanded") === "true";
    if (e.key === "ArrowDown") this.focusable(visible[Math.min(at + 1, visible.length - 1)], true);
    else if (e.key === "ArrowUp") this.focusable(visible[Math.max(at - 1, 0)], true);
    else if (e.key === "Home") this.focusable(visible[0], true);
    else if (e.key === "End") this.focusable(visible.at(-1), true);
    else if (e.key === "ArrowRight") expanded ? this.focusable(visible[Math.min(at + 1, visible.length - 1)], true) : guard(() => this.expand(item, true));
    else if (e.key === "ArrowLeft") {
      const parent = item.parentElement.closest("[role=treeitem]");
      if (expanded) guard(() => this.expand(item, false));
      else if (parent) this.focusable(parent, true);
    } else if (e.key === "Enter" || e.key === " ") item.dataset.path ? this.open(this.places.get(item)) : guard(() => this.expand(item, !expanded));
    else return;
    e.preventDefault();
  }
}

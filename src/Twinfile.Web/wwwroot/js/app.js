// Vzhled (Auto / Světlý / Tmavý) a mobilní nabídka. Načítá se v hlavičce, aby stránka neproblikla.
(() => {
  const key = "twinfile-theme";
  const root = document.documentElement;
  let choice = "auto";
  try { choice = localStorage.getItem(key) ?? "auto"; } catch { /* zakázané úložiště: platí systém */ }

  const apply = () => {
    if (choice === "light" || choice === "dark") root.dataset.theme = choice; else delete root.dataset.theme;
    for (const b of document.querySelectorAll("[data-theme-choice]")) b.setAttribute("aria-pressed", String(b.dataset.themeChoice === choice));
  };
  const menu = open => {
    document.querySelector(".layout")?.classList.toggle("menu-open", open);
    document.querySelector("[data-menu]")?.setAttribute("aria-expanded", String(open));
  };

  // Instalace jako aplikace; bez podpory v prohlížeči web funguje dál jako obyčejná stránka.
  if ("serviceWorker" in navigator) addEventListener("load", () => navigator.serviceWorker.register("/sw.js").catch(() => { }));

  apply();
  addEventListener("DOMContentLoaded", apply);
  addEventListener("storage", e => { if (e.key === key) { choice = e.newValue ?? "auto"; apply(); } });
  addEventListener("click", e => {
    const theme = e.target.closest("[data-theme-choice]");
    if (theme) {
      choice = theme.dataset.themeChoice;
      try { if (choice === "auto") localStorage.removeItem(key); else localStorage.setItem(key, choice); } catch { /* platí jen pro tuto stránku */ }
      apply();
    } else if (e.target.closest("[data-menu]")) {
      menu(!document.querySelector(".layout.menu-open"));
    } else if (e.target.closest(".menu-backdrop")) {
      menu(false);
    }
  });
  addEventListener("keydown", e => {
    if (e.key === "Escape" && document.querySelector(".layout.menu-open")) {
      menu(false);
      document.querySelector("[data-menu]")?.focus();
    }
  });
})();

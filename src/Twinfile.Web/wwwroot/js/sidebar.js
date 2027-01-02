// Připnuté složky, vlastní sekce a servery.
import { api, ask, check, el, guard, shared, t, toast } from "./ui.js";

const same = (a, b) => a.includes("|") || b.includes("|") ? a === b : a.replace(/[\\/]+$/, "").toLowerCase() === b.replace(/[\\/]+$/, "").toLowerCase();
const cancel = () => ({ label: t("Zrušit"), value: "" });

export class Sidebar {
  /** open(cesta) otevře složku v aktivním panelu, changed() překreslí strom, leave(jméno) přesune panely ze serveru jinam. */
  constructor(places, view, open, changed, leave) {
    Object.assign(this, { places, view, open, changed, leave });
  }

  async send(path, body) {
    this.view = await api(path, body);
    this.changed();
  }

  // ---------- obsah ----------

  folder(folder, section) {
    const label = section === null ? t("Odepnout z rychlého přístupu") : t("Odebrat ze sekce");
    return {
      name: folder.name, path: folder.path, icon: "folder",
      menu: () => [folder.own ? { label, icon: "x", run: () => guard(() => this.send("sidebar/pin", { path: folder.path, section, pinned: false })) } : this.foreign()]
    };
  }

  foreign() { return { label: t("Je z desktopu, uprav ji tam"), disabled: true }; }

  server(server) {
    const smb = server.kind === "Smb";
    const connect = () => this.connect(server.name);
    const enter = () => guard(async () => { const path = await connect(); if (path) await this.open(path); });
    return {
      name: server.name, path: smb ? server.address : server.name + "|/", icon: smb ? "network" : "server", prepare: connect, enter,
      menu: () => [{ label: t("Připojit"), icon: "log-in", run: enter },
        ...(!smb && server.connected ? [{ label: t("Odpojit"), icon: "log-out", run: () => guard(() => this.disconnect(server.name)) }] : []),
        ...(server.own ? [{ label: t("Upravit…"), icon: "pencil", run: () => guard(() => this.editServer(server)) }, { label: t("Odebrat"), icon: "trash-2", run: () => guard(() => this.removeServer(server)) }] : [this.foreign()])]
    };
  }

  /** Skupiny pro strom, ve stejném pořadí jako v desktopu. */
  groups() {
    const { pinned, sections, servers } = this.view;
    const drives = this.places.filter(p => p.kind !== "folder").map(p => ({ ...p, icon: p.kind === "drive" ? "hard-drive" : p.kind }));
    return [
      { id: "quick", name: t("Rychlý přístup"), menu: () => [this.addSection()], items: [...this.places.filter(p => p.kind === "folder").map(p => ({ ...p, icon: "folder" })), ...pinned.map(f => this.folder(f, null))] },
      ...sections.map(s => ({ id: "section:" + s.name, name: s.name, menu: () => this.sectionMenu(s), items: s.folders.map(f => this.folder(f, s.name)) })),
      ...(shared ? [] : [{ id: "computer", name: t("Tento počítač"), items: drives }]),
      { id: "servers", name: t("Servery"), menu: () => [this.addServer()], items: servers.map(s => this.server(s)) }
    ];
  }

  /** Nabídka „Připnout do“ pro jednu složku. */
  pinMenu(path, name) {
    const target = (label, section, folders) => {
      const found = folders.find(f => same(f.path, path));
      return {
        label, checked: !!found, disabled: found && !found.own, detail: found && !found.own ? t("z desktopu") : "",
        run: () => guard(() => this.send("sidebar/pin", { path: found?.path ?? path, section, pinned: !found }))
      };
    };
    return [{ heading: t("Připnout „{0}“ do", name) }, target(t("Rychlý přístup"), null, this.view.pinned), ...this.view.sections.map(s => target(s.name, s.name, s.folders)), "-", this.addSection(path)];
  }

  // ---------- sekce ----------

  addSection(path) {
    return {
      label: t("Nová sekce…"), icon: "plus", run: () => guard(async () => {
        const name = await this.sectionName(t("Nová sekce"), "", t("Vytvořit"));
        if (!name) return;
        await this.send("sidebar/section", { newName: name });
        if (path) await this.send("sidebar/pin", { path, section: name, pinned: true });
      })
    };
  }

  async sectionName(title, value, button) {
    const input = el("input", { type: "text", value, required: true, autofocus: true });
    return await ask({ title, content: [el("label", { className: "field" }, t("Název sekce"), input)], buttons: [{ label: button, value: "ok", kind: "primary", checks: true }, cancel()] }) === "ok" ? input.value.trim() : "";
  }

  sectionMenu(section) {
    if (!section.own) return [this.foreign()];
    const own = this.view.sections.filter(s => s.own);
    const at = own.indexOf(section);
    const change = body => guard(() => this.send("sidebar/section", { name: section.name, ...body }));
    return [
      { label: t("Přejmenovat sekci…"), icon: "pencil", run: async () => { const newName = await this.sectionName(t("Přejmenovat sekci"), section.name, t("Přejmenovat")); if (newName) change({ newName }); } },
      { label: t("Posunout nahoru"), icon: "arrow-up", disabled: at === 0, run: () => change({ move: -1 }) },
      { label: t("Posunout dolů"), icon: "arrow-down", disabled: at === own.length - 1, run: () => change({ move: 1 }) },
      "-",
      { label: t("Odebrat sekci"), icon: "trash-2", run: async () => {
        if (section.folders.length && await ask({ title: t("Odebrat sekci „{0}“?", section.name), content: [el("p", {}, t("Složky na disku zůstanou."))], buttons: [{ label: t("Odebrat"), value: "ok", kind: "danger" }, { ...cancel(), focus: true }] }) !== "ok") return;
        guard(() => this.send("sidebar/section/remove", { name: section.name }));
      } }
    ];
  }

  // ---------- servery ----------

  addServer() { return { label: t("Nové připojení…"), icon: "plus", run: () => guard(() => this.editServer(null)) }; }

  async removeServer(server) {
    if (await ask({ title: t("Odebrat připojení „{0}“?", server.name), content: [el("p", {}, t("Soubory na serveru zůstanou."))], buttons: [{ label: t("Odebrat"), value: "ok", kind: "danger" }, { ...cancel(), focus: true }] }) === "ok") {
      await this.send("server/remove", { name: server.name });
    }
  }

  async editServer(server) {
    const input = (value, more = {}) => el("input", { type: "text", value, spellcheck: false, autocomplete: "off", autocapitalize: "none", ...more });
    const row = (label, node) => { const text = el("span", {}, label); return Object.assign(el("label", { className: "field" }, text, node), { text }); };
    const kinds = [["Sftp", "SFTP"], ["Smb", t("SMB (sdílená složka)")], ["S3", "S3 (RustFS, MinIO, AWS)"], ["Ftps", t("FTPS (šifrované FTP)")], ["Ftp", t("FTP (nešifrované)")]].filter(([value]) => !shared || value !== "Smb").map(([value, label]) => {
      const radio = el("input", { type: "radio", name: "kind", value, checked: value === (server?.kind ?? "Sftp"), onchange: () => {
        // Ručně zadaný port zůstane, výchozí se přepne podle typu.
        if (["21", "22"].includes(port.value)) port.value = value.startsWith("Ftp") ? 21 : 22;
        update();
      } });
      return Object.assign(el("label", { className: "check" }, radio, label), { radio });
    });
    const name = input(server?.name ?? "", { autofocus: true });
    const address = input(server?.address ?? "", { required: true });
    const port = input(server?.port || 22, { inputMode: "numeric", pattern: "[0-9]{1,5}", required: true });
    const user = input(server?.user ?? "");
    const secret = el("input", { type: "password", autocomplete: "off", placeholder: server?.remembered ? t("Uložené, vyplň jen pro změnu") : "" });
    const key = input(server?.privateKeyPath ?? "");
    const region = input(server?.region ?? "us-east-1");
    const remember = check(shared ? t("Uložit heslo (zašifrované na serveru)") : this.view.canRemember ? t("Uložit heslo (zašifrované pro můj účet Windows)") : t("Heslo jde uložit jen na Windows"), !!server?.remembered);
    remember.input.disabled = !this.view.canRemember;
    const rows = { address: row("", address), port: row(t("Port"), port), user: row("", user), secret: row("", secret), key: row(t("Soubor se soukromým klíčem (nepovinné)"), key), region: row(t("Region"), region) };
    const plain = el("p", { className: "muted" }, t("Heslo i soubory půjdou po síti nešifrovaně. Jestli to server umí, zvol FTPS nebo SFTP."));
    const kind = () => kinds.find(k => k.radio.checked).radio.value;
    const update = () => {
      const now = kind();
      rows.address.text.textContent = { Sftp: t("Server"), Ftps: t("Server"), Ftp: t("Server"), Smb: t("Cesta (\\\\server\\sdílení)"), S3: t("Adresa (například http://nas:9000)") }[now];
      rows.user.text.textContent = { Sftp: t("Uživatel"), Ftps: t("Uživatel (prázdné = anonymně)"), Ftp: t("Uživatel (prázdné = anonymně)"), Smb: t("Uživatel (prázdné = přihlášený účet)"), S3: "Access key" }[now];
      rows.secret.text.textContent = { Sftp: shared ? t("Heslo") : t("Heslo (nebo heslo ke klíči)"), Ftps: t("Heslo"), Ftp: t("Heslo"), Smb: t("Heslo"), S3: "Secret key" }[now];
      rows.key.hidden = shared || now !== "Sftp";
      rows.port.hidden = port.disabled = now === "Smb" || now === "S3";
      plain.hidden = now !== "Ftp";
      rows.region.hidden = now !== "S3";
    };
    update();
    const error = el("div", { className: "alert err", hidden: true });
    error.setAttribute("role", "alert");
    const content = [error, el("fieldset", { className: "ex-kinds" }, el("legend", {}, t("Typ")), ...kinds), plain, row(t("Název"), name), ...Object.values(rows), remember];
    // Po chybě se dialog otevře znovu s tím, co už bylo vyplněné.
    while (await ask({ title: server ? t("Upravit připojení") : t("Nové připojení"), content, buttons: [{ label: server ? t("Uložit") : t("Připojit"), value: "ok", kind: "primary", checks: true }, cancel()] }) === "ok") {
      try {
        await this.send("server", {
          original: server?.name, name: name.value, kind: kind(), address: address.value, port: port.disabled ? 0 : Number(port.value), user: user.value,
          privateKeyPath: key.value, region: region.value, secret: secret.value, remember: remember.input.checked
        });
      } catch (e) {
        error.textContent = e.message;
        error.hidden = false;
        continue;
      }
      if (server) return;
      const path = await this.connect(name.value.trim() || address.value.trim(), secret.value || undefined);
      if (path) await this.open(path);
      return;
    }
  }

  /** Připojí se a vrátí cestu, kde začít, nebo null, když to uživatel zrušil. */
  async connect(name, secret) {
    const request = { name, secret };
    let typed = false;
    let failure = "";
    const waiting = setTimeout(() => toast(t("Připojuji se k „{0}“…", name)), 400);
    try {
      while (true) {
        let result;
        try {
          result = await api("server/connect", request);
        } catch (e) {
          if (!typed) throw e;
          // Nejspíš překlep v hesle.
          failure = e.message;
          result = { password: true };
        }
        clearTimeout(waiting);
        document.querySelector(".toast")?.remove();
        if (result.path) {
          const server = this.view.servers.find(s => s.name === name);
          if (server) server.connected = true;
          return result.path;
        }
        if (result.fingerprint) {
          const answer = await ask({
            title: result.changed ? t("Změněný klíč serveru") : t("Neznámý server"),
            content: [el("p", {}, result.message), el("p", {}, t("Otisk SHA256:"), el("br"), el("code", { className: "ex-fingerprint" }, result.fingerprint)), el("p", {}, t("Pokračuj, jen když otisk odpovídá tvému serveru."))],
            buttons: [{ label: result.changed ? t("Přijmout nový klíč") : t("Důvěřovat"), value: "ok", kind: result.changed ? "danger" : "primary" }, { ...cancel(), focus: true }]
          });
          if (answer !== "ok") return null;
          request.fingerprint = result.fingerprint;
        } else {
          const input = el("input", { type: "password", autocomplete: "off", autofocus: true });
          const error = failure ? [Object.assign(el("div", { className: "alert err" }, failure), { role: "alert" })] : [];
          if (await ask({ title: name, content: [...error, el("label", { className: "field" }, t("Heslo"), input)], buttons: [{ label: t("Připojit"), value: "ok", kind: "primary" }, cancel()] }) !== "ok") return null;
          request.secret = input.value;
          typed = true;
        }
      }
    } finally {
      clearTimeout(waiting);
    }
  }

  /** Jméno serveru, na kterém složka leží, nebo null. */
  serverOf(path) { return this.view.servers.find(s => path.startsWith(s.name + "|"))?.name ?? null; }

  /** Ukončí spojení. Uložené heslo zůstává. */
  async disconnect(name) {
    const { busy } = await api("server/disconnect", { name });
    if (busy.length) {
      const answer = await ask({
        title: t("Odpojit „{0}“?", name), content: [el("p", {}, t("Přeruší se rozpracované úlohy:")), el("ul", {}, ...busy.map(b => el("li", {}, b)))],
        buttons: [{ label: t("Odpojit"), value: "ok", kind: "danger" }, { ...cancel(), focus: true }]
      });
      if (answer !== "ok") return;
    }
    // Panely odejdou dřív, jinak by se po přerušené úloze načetly znovu a server zase připojily.
    await this.leave(name);
    if (busy.length) await api("server/disconnect", { name, force: true });
    const server = this.view.servers.find(s => s.name === name);
    if (server) server.connected = false;
    this.changed();
    toast(t("Server „{0}“ je odpojený.", name));
  }

  /** Když akce narazí na nepřipojený server, připojí se a zkusí ji znovu. */
  async connected(action) {
    try {
      return await action();
    } catch (e) {
      if (!e.server) throw e;
      return await this.connect(e.server) ? await action() : null;
    }
  }
}

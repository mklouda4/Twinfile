// Příkazová řádka pod panely. Ovládá se stejně jako v desktopu.
import { el, problem, t } from "./ui.js";

const KINDS = ["", "error", "result"];
/** Starší řádky výstupu se zahazují, ať stránka nezpomalí. */
const MAX_LINES = 5000;
const SAFE = /^[\p{L}\p{N}_.][\p{L}\p{N}_.\-]*$/u;

export class CommandLine {
  /**
   * @param folder vrátí složku na disku, nebo null
   * @param go otevře složku po příkazu cd
   * @param done zavolá se po skončení příkazu
   * @param leave vrátí fokus do seznamu
   */
  constructor(node, { folder, go, done, leave, kind, onKind }) {
    Object.assign(this, { folder, go, done, leave });
    this.form = node.querySelector("form");
    this.prompt = node.querySelector(".ex-prompt");
    this.input = node.querySelector("input");
    this.kind = node.querySelector("select");
    this.run = node.querySelector("[type=submit]");
    this.stopButton = node.querySelector("[data-stop]");
    this.panel = node.querySelector(".ex-output");
    this.output = this.panel.querySelector("[tabindex]");
    this.live = document.getElementById("ex-live");
    this.history = [];
    this.position = 0;
    this.running = null;
    if ([...this.kind.options].some(o => o.value === kind)) this.kind.value = kind;
    this.kind.addEventListener("change", () => onKind(this.kind.value));
    this.form.addEventListener("submit", e => { e.preventDefault(); this.execute(false); });
    this.input.addEventListener("keydown", e => this.press(e));
    this.output.addEventListener("keydown", e => {
      if (e.key === "Escape") this.hide();
      else if (this.stops(e)) this.stop();
      else return;
      e.preventDefault();
    });
    this.stopButton.addEventListener("click", () => { this.stop(); this.input.focus(); });
    node.querySelector("[data-hide]").addEventListener("click", () => this.hide());
    addEventListener("beforeunload", e => { if (this.running) e.preventDefault(); });
  }

  update() {
    const folder = this.folder();
    this.prompt.textContent = folder ? folder + ">" : "";
    this.prompt.title = folder ?? "";
    this.input.placeholder = folder ? "" : t("Příkazy jdou spouštět jen ve složce na disku");
    this.input.disabled = this.run.disabled = !folder;
  }

  /** Ctrl+C zastaví příkaz, jen když není co kopírovat. */
  stops(e) {
    return e.ctrlKey && e.key.toLowerCase() === "c" && this.running && getSelection().isCollapsed && this.input.selectionStart === this.input.selectionEnd;
  }

  press(e) {
    if (e.key === "Enter" && e.shiftKey) this.execute(true);
    else if (e.key === "ArrowUp") { if (this.position > 0) this.recall(--this.position); }
    else if (e.key === "ArrowDown") { if (this.position < this.history.length) this.recall(++this.position); }
    else if (this.stops(e)) this.stop();
    else if (e.key === "Escape") { if (this.input.value) this.input.value = ""; else this.hide(); }
    else return;
    e.preventDefault();
  }

  recall(index) {
    this.input.value = this.history[index] ?? "";
    this.input.setSelectionRange(this.input.value.length, this.input.value.length);
  }

  remember(command) {
    this.history = [...this.history.filter(c => c !== command), command];
    this.position = this.history.length;
    this.input.value = "";
  }

  /** Vloží jméno na místo kurzoru, s uvozovkami jen když jsou potřeba. PowerShell bere jako apostrof i ty typografické. */
  insert(name) {
    if (this.input.disabled) return;
    const quoted = SAFE.test(name) ? name : this.kind.value === "Cmd" ? `"${name}"` : this.kind.value === "Bash" ? `'${name.replaceAll("'", "'\\''")}'` : `'${name.replace(/['\u2018\u2019\u201A\u201B]/g, "$&$&")}'`;
    const at = this.input.selectionStart;
    this.input.setRangeText((at > 0 && this.input.value[at - 1] !== " " ? " " : "") + quoted + " ", at, this.input.selectionEnd, "end");
    this.input.focus();
  }

  hide() {
    this.panel.hidden = true;
    this.leave();
  }

  stop() { this.running?.abort(); }

  append(lines) {
    this.panel.hidden = false;
    const { output } = this;
    const follow = output.scrollHeight - output.scrollTop - output.clientHeight < 40;
    output.append(...lines.slice(-MAX_LINES).map(([kind, text]) => el("div", { className: KINDS[kind] ?? kind }, text || " ")));
    if (output.childElementCount > MAX_LINES) {
      const range = document.createRange();
      range.setStart(output, 0);
      range.setEndBefore(output.children[output.childElementCount - MAX_LINES]);
      range.deleteContents();
    }
    if (follow) output.scrollTop = output.scrollHeight;
  }

  async execute(inWindow) {
    const command = this.input.value.trim();
    const path = this.folder();
    if (!command || !path) return;
    if (/^(cls|clear)$/i.test(command)) {
      this.remember(command);
      this.output.replaceChildren();
      return;
    }
    if (this.running) return this.append([[1, t("Předchozí příkaz ještě běží. Zastavíš ho Ctrl+C.")]]);
    this.remember(command);
    const running = this.running = new AbortController();
    let started = false;
    try {
      const response = await fetch("api/shell", {
        method: "POST", signal: running.signal, headers: { "Content-Type": "application/json", "X-Twinfile": "1" },
        body: JSON.stringify({ path, command, kind: this.kind.value, window: inWindow })
      });
      if (!response.ok) throw new Error(await problem(response.status, () => response.json()));
      if (response.status === 204) return;
      if (response.headers.get("Content-Type")?.startsWith("application/json")) return await this.go((await response.json()).go);
      started = true;
      this.stopButton.hidden = false;
      this.run.hidden = true;
      this.append([["command", `${path}> ${command}`]]);
      this.output.scrollTop = this.output.scrollHeight;
      let rest = "";
      let result = "";
      const decoder = new TextDecoder();
      const reader = response.body.getReader();
      for (let part; !(part = await reader.read()).done;) {
        const batches = (rest + decoder.decode(part.value, { stream: true })).split("\n");
        rest = batches.pop();
        for (const lines of batches.map(b => JSON.parse(b))) {
          this.append(lines);
          result = lines.at(-1)[1];
        }
      }
      this.live.textContent = result;
    } catch (e) {
      this.append(running.signal.aborted ? [[2, t("Zastaveno")]] : [[1, e.message]]);
      this.live.textContent = running.signal.aborted ? t("Zastaveno") : e.message;
    } finally {
      this.running = null;
      this.stopButton.hidden = true;
      this.run.hidden = false;
      if (started) this.done();
    }
  }
}

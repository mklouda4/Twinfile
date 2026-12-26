// Nahrávání souborů a složek z počítače. Každý soubor jde samostatně, takže chyba jednoho nezastaví ostatní.
import { api, askConflict, count, jobRow, number, problem, size, t, toast } from "./ui.js";

const PARALLEL = 4;
const uploads = new Set();
addEventListener("beforeunload", e => { if (uploads.size) e.preventDefault(); });

/** Přetažené soubory i s obsahem složek. Položky se musí přečíst hned, po návratu z události už nejsou. */
export async function dropped(transfer) {
  const entries = [...transfer.items].filter(i => i.kind === "file").map(i => ({ entry: i.webkitGetAsEntry?.(), file: i.getAsFile() }));
  const result = { files: [], folders: [], errors: [] };
  const walk = async (entry, prefix) => {
    const name = prefix + entry.name;
    try {
      if (entry.isFile) {
        result.files.push({ name, file: await new Promise((ok, fail) => entry.file(ok, fail)) });
        return;
      }
      result.folders.push(name);
      const reader = entry.createReader();
      // Prohlížeč vrací obsah složky po částech, konec pozná až prázdná odpověď.
      for (let part; (part = await new Promise((ok, fail) => reader.readEntries(ok, fail))).length;) for (const child of part) await walk(child, name + "/");
    } catch (e) {
      result.errors.push({ path: name, message: e.message });
    }
  };
  for (const { entry, file } of entries) {
    if (entry) await walk(entry, "");
    else if (file) result.files.push({ name: file.name, file });
  }
  return result;
}

export const chosen = input => ({ files: [...input.files].map(file => ({ name: file.webkitRelativePath || file.name, file })), folders: [], errors: [] });

function send(path, item, mode, onProgress, signal) {
  return new Promise((resolve, reject) => {
    const request = new XMLHttpRequest(); // fetch zatím průběh odesílání neukáže
    request.open("POST", "api/upload?" + new URLSearchParams({ path, name: item.name, mode, time: new Date(item.file.lastModified).toISOString() }));
    request.setRequestHeader("X-Twinfile", "1");
    request.setRequestHeader("Content-Type", "application/octet-stream");
    request.upload.onprogress = e => onProgress(e.loaded);
    request.onload = async () => request.status < 300 ? resolve() : reject(new Error(await problem(request.status, () => JSON.parse(request.responseText))));
    request.onerror = () => reject(new Error(t("Spojení se přerušilo.")));
    request.onabort = () => reject(new DOMException("", "AbortError"));
    signal.addEventListener("abort", () => request.abort(), { once: true });
    request.send(item.file);
  });
}

async function resolveConflicts(path, files) {
  const existing = new Map((await api("upload/check", { path, names: files.map(f => f.name) })).map(x => [x.name, x]));
  const queue = [];
  let same = null;
  let skipped = 0;
  for (const item of files) {
    const target = existing.get(item.name);
    if (!target || target.dir) { queue.push({ item, mode: "New" }); continue; }
    const answer = same ?? await askConflict(item.name, { size: item.file.size, time: item.file.lastModified }, target);
    if (answer.choice === "Cancel") return null;
    if (answer.all) same = answer;
    if (answer.choice === "Skip" || (answer.choice === "OverwriteOlder" && item.file.lastModified <= Date.parse(target.time))) skipped++;
    else queue.push({ item, mode: answer.choice === "KeepBoth" ? "KeepBoth" : "Overwrite" });
  }
  return { queue, skipped };
}

export async function upload(box, path, { files, folders, errors }, onDone) {
  if (!files.length && !folders.length && !errors.length) return toast(t("Není nic vybráno."));
  const plan = await resolveConflicts(path, files);
  if (!plan) return;
  const title = t("Nahrávám {0}", count(files.length, "soubor", "soubory", "souborů"));
  const total = plan.queue.reduce((sum, q) => sum + q.item.file.size, 0);
  const active = new Map();
  const abort = new AbortController();
  const started = performance.now();
  let row, sent = 0, done = 0, running = true, frame = 0;

  const draw = () => {
    frame = 0;
    const now = sent + [...active.values()].reduce((a, b) => a + b, 0);
    const text = running ? `${number(done)} / ${number(plan.queue.length)}, ${size(now)} / ${size(total)}, ${size(Math.round(now / Math.max(0.1, (performance.now() - started) / 1000)))}/s`
      : abort.signal.aborted ? t("zrušeno") : errors.length ? count(errors.length, "chyba", "chyby", "chyb") : t("hotovo") + (plan.skipped ? ", " + t("přeskočeno {0}", number(plan.skipped)) : "");
    const next = jobRow({ title, text, running, value: total ? now / total : undefined, failed: !running && errors.length > 0, errors: running ? [] : errors, onClose: () => running ? abort.abort() : row.remove() });
    const focused = row?.contains(document.activeElement);
    row ? row.replaceWith(next) : box.append(next);
    row = next;
    if (focused) row.querySelector("button").focus();
  };
  const redraw = () => { frame ||= requestAnimationFrame(draw); };

  uploads.add(abort);
  draw();
  try {
    if (folders.length) await api("upload/folders", { path, names: folders });
    const queue = [...plan.queue];
    await Promise.all(Array.from({ length: PARALLEL }, async () => {
      for (let next; !abort.signal.aborted && (next = queue.shift());) {
        const { item, mode } = next;
        active.set(item, 0);
        try {
          await send(path, item, mode, loaded => { active.set(item, Math.min(loaded, item.file.size)); redraw(); }, abort.signal);
          done++;
        } catch (e) {
          if (e.name !== "AbortError") errors.push({ path: item.name, message: e.message });
        }
        active.delete(item);
        sent += item.file.size;
        redraw();
      }
    }));
  } catch (e) {
    errors.push({ path, message: e.message });
  } finally {
    running = false;
    uploads.delete(abort);
    cancelAnimationFrame(frame);
    draw();
    if (!errors.length) setTimeout(() => row.remove(), 4000);
    onDone(`${title}: ${row.querySelector(".muted").textContent}`);
  }
}

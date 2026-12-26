using System.IO.Compression;
using System.Text;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Localization;
using Twinfile.Core.Operations;

namespace Twinfile.Web.Explorer;

/// <summary>Balí soubory a složky do ZIPu rovnou při odesílání, nic si neukládá na disk ani do paměti.</summary>
public static class ZipDownload
{
    private static readonly HashSet<string> Packed = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".7z", ".rar", ".gz", ".jpg", ".jpeg", ".png", ".webp", ".mp3", ".mp4", ".mkv", ".mov", ".docx", ".xlsx", ".pptx"
    };

    public static async Task WriteAsync(Stream output, IFileSystem fs, IReadOnlyList<FileEntry> entries, CancellationToken ct)
    {
        List<string> problems = [];
        await using ZipArchive zip = await ZipArchive.CreateAsync(output, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8, ct);
        Stack<(FileEntry Entry, string Name)> rest = new(entries.Reverse().Select(e => (e, e.Name)));
        while (rest.TryPop(out (FileEntry Entry, string Name) item))
        {
            ct.ThrowIfCancellationRequested();
            Stream source;
            try
            {
                // Jméno ze serveru může obsahovat třeba „..\“ a při rozbalení na Windows by soubor skončil jinde.
                CopyEngine.CheckName(LocalFileSystem.Instance, item.Entry.Name);
                if (item.Entry.IsDirectory)
                {
                    // Odkaz na složku může vést zpátky nahoru a balení by neskončilo.
                    if (item.Entry.IsLink)
                    {
                        problems.Add(L.F($"{item.Name}: odkaz na jinou složku, vynechán"));
                        continue;
                    }
                    IReadOnlyList<FileEntry> children = await fs.ListAsync(item.Entry.Path, ct);
                    if (children.Count == 0)
                    {
                        Create(item.Name + "/", item.Entry.ModifiedUtc, CompressionLevel.NoCompression);
                    }
                    foreach (FileEntry child in children.Reverse())
                    {
                        rest.Push((child, item.Name + "/" + child.Name));
                    }
                    continue;
                }
                source = await fs.OpenReadAsync(item.Entry.Path, ct);
            }
            catch (Exception ex) when (CopyEngine.IsExpected(ex, ct))
            {
                problems.Add($"{item.Name}: {ex.Message}");
                continue;
            }
            // Chyba uprostřed souboru stahování přeruší: poškozený soubor nesmí vypadat jako v pořádku.
            await using (source)
            {
                ZipArchiveEntry entry = Create(item.Name, item.Entry.ModifiedUtc, Packed.Contains(Path.GetExtension(item.Name)) ? CompressionLevel.NoCompression : CompressionLevel.Fastest);
                await using Stream target = await entry.OpenAsync(ct);
                await source.CopyToAsync(target, 1 << 20, ct);
            }
        }
        if (problems.Count > 0)
        {
            await using Stream target = await Create(L.T("_nestaženo.txt"), DateTime.UtcNow, CompressionLevel.Fastest).OpenAsync(ct);
            await target.WriteAsync(Encoding.UTF8.GetBytes(L.T("Tyto položky v archivu chybí:") + "\r\n\r\n" + string.Join("\r\n", problems)), ct);
        }

        ZipArchiveEntry Create(string name, DateTime modifiedUtc, CompressionLevel level)
        {
            ZipArchiveEntry entry = zip.CreateEntry(name, level);
            DateTime local = modifiedUtc.ToLocalTime();
            // ZIP umí jen roky 1980 až 2107.
            entry.LastWriteTime = local.Year is >= 1980 and <= 2107 ? local : new DateTime(1980, 1, 1);
            return entry;
        }
    }
}

using Twinfile.Core.FileSystems;
using Twinfile.Core.Localization;
using Twinfile.Core.Operations;

namespace Twinfile.Web.Explorer;

public sealed record UploadNames(string? Path, string[]? Names);

public sealed record UploadConflict(string Name, bool Dir, long Size, DateTime Time);

public enum UploadMode
{
    /// <summary>Existující soubor je chyba.</summary>
    New,
    Overwrite,
    KeepBoth
}

/// <summary>Soubory z prohlížeče. Jméno je cesta pod cílovou složkou oddělená lomítky.</summary>
public static class Uploads
{
    public static async Task<IReadOnlyList<UploadConflict>> FindExistingAsync(Location target, IEnumerable<string> names, CancellationToken ct)
    {
        List<UploadConflict> found = [];
        HashSet<string> missing = new(StringComparer.Ordinal);
        foreach (string name in names)
        {
            string[] parts = Split(target, name);
            // V nové složce nic být nemůže, na soubory v ní se není třeba ptát.
            if (Enumerable.Range(1, parts.Length - 1).Any(n => missing.Contains(string.Join('/', parts[..n]))))
            {
                continue;
            }
            Location place = target;
            for (int i = 0; i < parts.Length; i++)
            {
                place = place.Child(parts[i]);
                FileEntry? entry = await place.FileSystem.FindAsync(place.Path, ct);
                if (entry == null)
                {
                    missing.Add(string.Join('/', parts[..(i + 1)]));
                    break;
                }
                if (i == parts.Length - 1)
                {
                    found.Add(new UploadConflict(name, entry.IsDirectory, entry.Size, entry.ModifiedUtc));
                }
            }
        }
        return found;
    }

    public static async Task CreateFolderAsync(Location target, string name, CancellationToken ct) => await FolderAsync(target, Split(target, name), ct);

    public static async Task WriteAsync(Location target, string name, UploadMode mode, DateTime? modifiedUtc, Stream content, CancellationToken ct)
    {
        string[] parts = Split(target, name);
        Location file = (await FolderAsync(target, parts[..^1], ct)).Child(parts[^1]);
        FileEntry? existing = await file.FileSystem.FindAsync(file.Path, ct);
        if (existing is { IsDirectory: true } || (existing != null && mode == UploadMode.New))
        {
            throw new ExplorerException(L.T("Položka s tímto jménem už existuje."));
        }
        string path = existing != null && mode == UploadMode.KeepBoth ? await CopyEngine.FreeNameAsync(file.FileSystem, file.Path, ct) : file.Path;
        await file.FileSystem.WriteAsync(path, content, modifiedUtc, ct);
    }

    private static string[] Split(Location target, string? name)
    {
        string[] parts = (name ?? "").Split('/');
        foreach (string part in parts)
        {
            CopyEngine.CheckName(target.FileSystem, part);
        }
        return parts;
    }

    private static async Task<Location> FolderAsync(Location place, string[] parts, CancellationToken ct)
    {
        foreach (string part in parts)
        {
            place = place.Child(part);
            FileEntry? entry = await place.FileSystem.FindAsync(place.Path, ct);
            if (entry is { IsDirectory: false })
            {
                throw new ExplorerException(L.T("Na jedné straně je soubor a na druhé složka."));
            }
            if (entry == null)
            {
                try
                {
                    await place.FileSystem.CreateDirectoryAsync(place.Path, ct);
                }
                catch (IOException) when (!ct.IsCancellationRequested)
                {
                    // Souběžně nahrávaný soubor mohl stejnou složku založit dřív.
                    if (await place.FileSystem.FindAsync(place.Path, ct) is not { IsDirectory: true })
                    {
                        throw;
                    }
                }
            }
        }
        return place;
    }
}

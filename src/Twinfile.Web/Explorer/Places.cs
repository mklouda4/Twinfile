using System.Collections.Concurrent;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Localization;
using Twinfile.Core.Operations;

namespace Twinfile.Web.Explorer;

/// <summary>Chyba, kterou má uživatel vidět.</summary>
public sealed class ExplorerException(string message) : IOException(message);

public sealed record Place(string Name, string Path, string Kind, long Free = 0, long Total = 0);

public sealed record PathPart(string Text, string Path);

/// <summary>Jen přidané servery. Na disk toho, na kterém web běží, se odsud dostat nedá. Cesta se píše „Jméno|/složka“.</summary>
public sealed class ServerPlaces(Servers servers) : Places
{
    public override bool FolderSizes => false;

    public override IReadOnlyList<Place> All() => [];

    public override Location Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ExplorerException(L.T("Nejdřív otevři některý server."));
        }
        // Mezery na konci cesty se neořezávají, jméno jimi na Linuxu smí končit.
        string[] parts = text.Split(Inside, 2);
        string path = "/" + (parts.Length < 2 ? "" : parts[1].Trim('/'));
        if (path.Split('/').Any(p => p is "." or ".."))
        {
            throw new ExplorerException(L.T("Tenhle druh cesty nejde otevřít."));
        }
        return servers.Find(parts[0].Trim()) is { } server ? new Location(server, path) : throw Sidebar.Unknown(parts[0]);
    }
}

/// <summary>
/// Celý počítač tak, jak ho vidí účet, pod kterým web běží: disky, síťová sdílení i vnitřky archivů.
/// Jen pro místní režim; na serveru se smí jen přes <see cref="ServerPlaces"/>.
/// </summary>
public sealed class LocalPlaces(Servers servers, Sidebar sidebar) : Places
{
    // Zápisy do téhož ZIPu se řadí za sebe jen v rámci jedné instance.
    private readonly ConcurrentDictionary<string, ZipFileSystem> _zips = new(StringComparer.OrdinalIgnoreCase);

    public override bool FolderSizes => sidebar.FolderSizes;

    public override IReadOnlyList<Place> All()
    {
        List<Place> places = [];
        foreach (DriveInfo drive in DriveInfo.GetDrives())
        {
            string name = drive.Name.TrimEnd('\\');
            string kind = drive.DriveType == DriveType.Network ? "network" : "drive";
            try
            {
                // Odpojený síťový disk by zdržel celý seznam, proto se na místo ptáme jen u místních.
                if (drive.DriveType == DriveType.Network)
                {
                    places.Add(new Place(name, drive.Name, kind));
                }
                else if (drive.IsReady)
                {
                    places.Add(new Place(drive.VolumeLabel is { Length: > 0 } label ? $"{name} {label}" : name, drive.Name, kind, drive.AvailableFreeSpace, drive.TotalSize));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach ((string name, string path) in new[]
        {
            (L.T("Domů"), profile),
            (L.T("Plocha"), Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
            (L.T("Dokumenty"), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
            (L.T("Obrázky"), Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
            (L.T("Stažené"), Path.Combine(profile, "Downloads"))
        })
        {
            if (path != "" && Directory.Exists(path))
            {
                places.Add(new Place(name, path, "folder"));
            }
        }
        return places;
    }

    public override Location Parse(string? text)
    {
        text = (text ?? "").Trim().Trim('"');
        int inside = text.IndexOf(Inside);
        string path = inside < 0 ? text : text[..inside];
        if (inside >= 0 && servers.Find(path) is { } server)
        {
            string remote = "/" + text[(inside + 1)..].Trim('/');
            return new Location(server, remote);
        }
        if (inside > 0 && !Path.IsPathFullyQualified(path))
        {
            throw Sidebar.Unknown(path);
        }
        if (path.Length == 2 && path[1] == ':')
        {
            path += "\\";
        }
        // \\?\ a \\.\ obcházejí běžná pravidla cest a vedou i na zařízení.
        string slashes = path.Replace('/', '\\');
        if (slashes.StartsWith(@"\\?\", StringComparison.Ordinal) || slashes.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            throw new ExplorerException(L.T("Tenhle druh cesty nejde otevřít."));
        }
        if (path.Contains('\0') || !Path.IsPathFullyQualified(path))
        {
            throw new ExplorerException(L.T(@"Zadej celou cestu, třeba D:\Data nebo \\server\sdílení."));
        }
        path = Path.GetFullPath(path);
        if (path.StartsWith(@"\\", StringComparison.Ordinal) && path.Trim('\\').Split('\\', StringSplitOptions.RemoveEmptyEntries).Length < 2)
        {
            throw new ExplorerException(L.T(@"K serveru přidej i jméno sdílení: \\server\sdílení."));
        }
        if (inside < 0)
        {
            return new Location(LocalFileSystem.Instance, path);
        }
        IFileSystem archive = Archives.TryOpen(path) ?? throw new ExplorerException(L.T("Tenhle archiv nejde otevřít."));
        if (archive is ZipFileSystem zip)
        {
            archive = _zips.GetOrAdd(path, zip);
        }
        string inner = text[(inside + 1)..];
        return new Location(archive, inner == "" ? archive.Root : inner);
    }
}

/// <summary>Místa, která jde ve správci otevřít, a jejich zápis pro prohlížeč.</summary>
public abstract class Places
{
    /// <summary>Odděluje archiv nebo server od cesty uvnitř. Ve jménech na Windows být nemůže.</summary>
    public const char Inside = '|';

    /// <summary>Počítat velikosti složek samo, bez označení.</summary>
    public abstract bool FolderSizes { get; }

    public abstract IReadOnlyList<Place> All();

    public abstract Location Parse(string? text);

    public static string Format(IFileSystem fs, string path) => fs is LocalFileSystem ? path : (fs.ArchivePath ?? fs.DisplayName) + Inside + path;

    public static string? Parent(Location location)
    {
        if (location.FileSystem.GetParent(location.Path) is { Length: > 0 } parent && (location.FileSystem.ArchivePath == null || location.Path != location.FileSystem.Root))
        {
            return Format(location.FileSystem, parent);
        }
        return location.FileSystem.ArchivePath is { } archive ? Path.GetDirectoryName(archive) : null;
    }

    /// <summary>Cesta po jednotlivých složkách od kořene až sem, na každou jde kliknout.</summary>
    public static IReadOnlyList<PathPart> Parts(Location location)
    {
        IFileSystem fs = location.FileSystem;
        char separator = fs is LocalFileSystem ? Path.DirectorySeparatorChar : '/';
        List<PathPart> parts = [];
        for (string? path = location.Path; !string.IsNullOrEmpty(path); path = fs.GetParent(path))
        {
            bool isRoot = string.IsNullOrEmpty(fs.GetParent(path)) || path == fs.Root && fs is not LocalFileSystem;
            string text = !isRoot ? path.TrimEnd(separator).Split(separator)[^1]
                : fs is LocalFileSystem ? path : fs.ArchivePath is { } file ? Path.GetFileName(file) : fs.DisplayName;
            parts.Insert(0, new PathPart(text, Format(fs, path)));
            if (isRoot)
            {
                break;
            }
        }
        return fs.ArchivePath is { } archive && Path.GetDirectoryName(archive) is { } folder ? [.. Parts(new Location(LocalFileSystem.Instance, folder)), .. parts] : parts;
    }

    /// <summary>Položky ze stejné složky. Kořen disku ani archivu mezi nimi být nemůže.</summary>
    public async Task<(Location Folder, IReadOnlyList<FileEntry> Entries)> FindAsync(IReadOnlyList<string>? paths, CancellationToken ct)
    {
        if (paths is not { Count: > 0 })
        {
            throw new ExplorerException(L.T("Není nic vybráno."));
        }
        Location? folder = null;
        List<FileEntry> entries = [];
        foreach (string text in paths)
        {
            Location item = Parse(text);
            string parent = item.FileSystem.GetParent(item.Path) is { Length: > 0 } found && item.Path != item.FileSystem.Root
                ? found : throw new ExplorerException(L.T("Celý disk nebo archiv takhle použít nejde."));
            folder ??= new Location(item.FileSystem, parent);
            if (folder.FileSystem.Id != item.FileSystem.Id || !item.FileSystem.NameComparer.Equals(folder.Path, parent))
            {
                throw new ExplorerException(L.T("Položky musí být z jedné složky."));
            }
            entries.Add(await folder.FileSystem.FindAsync(item.Path, ct) ?? throw new ExplorerException(L.F($"{text} už neexistuje.")));
        }
        return (folder!, entries);
    }
}

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Twinfile.Core.FileSystems;

namespace Twinfile.Web.Files;

/// <summary>Cesta vede mimo povolenou složku, nebo neexistuje. Navenek se to nerozlišuje.</summary>
public sealed class NotAvailableException() : IOException("Soubor nebo složka není k dispozici.");

/// <summary>
/// Jedna povolená složka, jen pro čtení. Cesty jsou relativní k ní a oddělené lomítkem, kořen je prázdný text.
/// Každá cesta se před použitím přeloží přes všechny odkazy a musí skončit uvnitř složky.
/// </summary>
public sealed class SharedFolder : IFileSystem
{
    private const int MaxLinks = 40;

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly string _root;

    public SharedFolder(string name, string path)
    {
        Name = name;
        _root = Path.TrimEndingDirectorySeparator(RealPath(Path.GetFullPath(path)));
        if (!Directory.Exists(_root))
        {
            throw new DirectoryNotFoundException($"Složka „{name}“ neexistuje: {path}");
        }
    }

    public string Name { get; }

    public string Id => "web:" + Name;

    public string DisplayName => Name;

    public bool CanWrite => false;

    public bool PreservesTimestamps => true;

    public StringComparer NameComparer => LocalFileSystem.Instance.NameComparer;

    public string Root => "";

    public string Combine(string directory, string name) => directory.Length == 0 ? name : directory + "/" + name;

    public string? GetParent(string path)
    {
        if (path.Length == 0)
        {
            return null;
        }
        int slash = path.LastIndexOf('/');
        return slash < 0 ? "" : path[..slash];
    }

    public async Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken ct = default)
    {
        string real = await ResolveAsync(path, ct);
        if (!Directory.Exists(real))
        {
            throw new NotAvailableException();
        }
        IReadOnlyList<FileEntry> entries = await LocalFileSystem.Instance.ListAsync(real, ct);
        return [.. entries.Select(e => e with { Path = Combine(path, e.Name) })];
    }

    public async Task<FileEntry?> FindAsync(string path, CancellationToken ct = default)
    {
        FileEntry? entry = await LocalFileSystem.Instance.FindAsync(await ResolveAsync(path, ct), ct);
        return entry == null ? null : entry with { Name = path.Length == 0 ? Name : path[(path.LastIndexOf('/') + 1)..], Path = path };
    }

    public async Task<Stream> OpenReadAsync(string path, CancellationToken ct = default)
    {
        string real = await ResolveAsync(path, ct);
        if (!File.Exists(real))
        {
            throw new NotAvailableException();
        }
        FileStream stream = (FileStream)await LocalFileSystem.Instance.OpenReadAsync(real, ct);
        // Mezi kontrolou a otevřením mohl někdo soubor vyměnit za odkaz. Rozhoduje, co je opravdu otevřené.
        if (OpenedPath(stream.SafeFileHandle) is not { } opened || !IsInside(opened))
        {
            await stream.DisposeAsync();
            throw new NotAvailableException();
        }
        return stream;
    }

    public Task WriteAsync(string path, Stream content, DateTime? modifiedUtc, CancellationToken ct = default) => throw ReadOnly();

    public Task OverwriteAsync(string path, Stream content, CancellationToken ct = default) => throw ReadOnly();

    public Task CreateDirectoryAsync(string path, CancellationToken ct = default) => throw ReadOnly();

    public Task DeleteAsync(FileEntry entry, CancellationToken ct = default) => throw ReadOnly();

    public Task RenameAsync(FileEntry entry, string newPath, CancellationToken ct = default) => throw ReadOnly();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static NotSupportedException ReadOnly() => new("Webové rozhraní je jen pro čtení.");

    private Task<string> ResolveAsync(string path, CancellationToken ct) => Task.Run(() => Resolve(path), ct);

    private string Resolve(string path)
    {
        string current = _root;
        if (path.Length > 0)
        {
            foreach (string part in path.Split('/'))
            {
                if (!IsPlainName(part))
                {
                    throw new NotAvailableException();
                }
                current = Path.Combine(current, part);
            }
        }
        string real;
        try
        {
            real = RealPath(current);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new NotAvailableException();
        }
        return IsInside(real) ? real : throw new NotAvailableException();
    }

    /// <summary>Jméno, které neznamená nic jiného než položku v dané složce.</summary>
    private static bool IsPlainName(string name)
    {
        if (name is "" or "." or ".." || name.Contains('\0'))
        {
            return false;
        }
        // Windows: C:, soubor:proud, opačné lomítko a jména, která systém tiše zkrátí („a.“ je totéž co „a“).
        return !OperatingSystem.IsWindows()
            || (name.IndexOfAny(['\\', ':', '*', '?', '"', '<', '>', '|']) < 0 && !name.EndsWith('.') && !name.EndsWith(' '));
    }

    private bool IsInside(string real)
    {
        if (real.Equals(_root, PathComparison))
        {
            return true;
        }
        string prefix = Path.EndsInDirectorySeparator(_root) ? _root : _root + Path.DirectorySeparatorChar;
        return real.StartsWith(prefix, PathComparison);
    }

    /// <summary>Skutečná cesta bez odkazů v kterékoli části. Když ji nejde zjistit, skončí chybou.</summary>
    private static string RealPath(string path)
    {
        int links = 0;
        string root = Path.GetPathRoot(path)!;
        string current = root;
        Stack<string> rest = new(Parts(path, root));
        while (rest.TryPop(out string? part))
        {
            string next = Path.Combine(current, part);
            FileAttributes attributes = File.GetAttributes(next);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                FileSystemInfo info = (attributes & FileAttributes.Directory) != 0 ? new DirectoryInfo(next) : new FileInfo(next);
                if (info.LinkTarget is { } target)
                {
                    if (++links > MaxLinks)
                    {
                        throw new NotAvailableException();
                    }
                    string full = Path.GetFullPath(target, current);
                    root = Path.GetPathRoot(full)!;
                    foreach (string p in Parts(full, root))
                    {
                        rest.Push(p);
                    }
                    current = root;
                    continue;
                }
            }
            current = next;
        }
        return current;
    }

    /// <summary>Části cesty odzadu, aby šly rovnou na zásobník.</summary>
    private static IEnumerable<string> Parts(string path, string root) =>
        path[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries).Reverse();

    /// <summary>Kde otevřený soubor opravdu leží; null, když to nejde zjistit.</summary>
    private static string? OpenedPath(SafeFileHandle handle)
    {
        if (OperatingSystem.IsLinux())
        {
            return new FileInfo($"/proc/self/fd/{handle.DangerousGetHandle()}").LinkTarget;
        }
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }
        char[] buffer = new char[32768];
        uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
        if (length == 0 || length >= buffer.Length)
        {
            return null;
        }
        string path = new(buffer, 0, (int)length);
        return path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? @"\\" + path[8..]
            : path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] path, uint size, uint flags);
}

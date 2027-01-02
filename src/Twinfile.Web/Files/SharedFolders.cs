using Twinfile.Core.FileSystems;

namespace Twinfile.Web.Files;

public sealed class FolderOptions
{
    public string Name { get; set; } = "";

    public string Path { get; set; } = "";
}

/// <summary>Složky vyjmenované v nastavení. Nic jiného na serveru není vidět.</summary>
public sealed class SharedFolders
{
    private readonly Dictionary<string, SharedFolder> _byName;

    public SharedFolders(IConfiguration configuration, bool allowEmpty = false)
    {
        FolderOptions[] options = configuration.GetSection("Folders").Get<FolderOptions[]>() ?? [];
        if (options.Length == 0 && configuration["FoldersRoot"] is { Length: > 0 } root)
        {
            options = Inside(root);
        }
        if (options.Length == 0 && !allowEmpty)
        {
            throw new InvalidOperationException("Není co zpřístupnit: v nastavení chybí Folders a složka FoldersRoot není zadaná nebo je prázdná.");
        }
        if (options.FirstOrDefault(o => string.IsNullOrWhiteSpace(o.Name) || o.Name.Contains('/') || !System.IO.Path.IsPathFullyQualified(o.Path)) is { } wrong)
        {
            throw new InvalidOperationException($"Složka „{wrong.Name}“ v nastavení Folders potřebuje jméno bez lomítka a úplnou cestu.");
        }
        All = [.. options.Select(o => new SharedFolder(o.Name, o.Path))];
        _byName = All.ToDictionary(f => f.Name, StringComparer.Ordinal);
    }

    public IReadOnlyList<SharedFolder> All { get; }

    /// <summary>Každá viditelná podsložka je jedna povolená složka, takže se jejich jména nemusí nikde vypisovat.</summary>
    private static FolderOptions[] Inside(string root)
    {
        if (!System.IO.Path.IsPathFullyQualified(root) || !Directory.Exists(root))
        {
            throw new InvalidOperationException("FoldersRoot musí být úplná cesta k existující složce.");
        }
        return [.. new DirectoryInfo(root).EnumerateDirectories()
            .Where(d => !d.Name.StartsWith('.') && d.LinkTarget == null)
            .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(d => new FolderOptions { Name = d.Name, Path = d.FullName })];
    }

    public SharedFolder Get(string? name) =>
        name != null && _byName.TryGetValue(name, out SharedFolder? folder) ? folder : throw new NotAvailableException();

    /// <summary>Místo zapsané jako „složka/cesta“.</summary>
    public Location Parse(string? place)
    {
        string text = (place ?? "").Trim().Trim('/');
        int slash = text.IndexOf('/');
        return slash < 0 ? new Location(Get(text), "") : new Location(Get(text[..slash]), text[(slash + 1)..]);
    }
}

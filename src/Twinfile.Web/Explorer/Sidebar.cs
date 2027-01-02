using System.Text.Json;
using System.Text.Json.Serialization;
using Twinfile.Core.Localization;
using Twinfile.Core.Storage;

namespace Twinfile.Web.Explorer;

public sealed record PinnedFolder(string Name, string Path, bool Own);

public sealed record SectionView(string Name, bool Own, IReadOnlyList<PinnedFolder> Folders);

/// <summary>Server bez tajných údajů; heslo se do prohlížeče nikdy neposílá.</summary>
public sealed record ServerView(string Name, ConnectionKind Kind, bool Own, string Address, int Port, string User, string? PrivateKeyPath, string Region, bool Remembered, bool Connected = false);

public sealed record SidebarView(IReadOnlyList<PinnedFolder> Pinned, IReadOnlyList<SectionView> Sections, IReadOnlyList<ServerView> Servers, bool CanRemember, bool Shared);

public sealed record PinRequest(string? Path, string? Section, bool Pinned);

public sealed record SectionRequest(string? Name, string? NewName, int Move);

public sealed record ServerRequest(string? Original, string? Name, ConnectionKind Kind, string? Address, int Port, string? User, string? PrivateKeyPath, string? Region, string? Secret, bool Remember);

/// <summary>
/// Připnuté složky, sekce a servery. Co je v nastavení desktopu, se jen čte: desktop ho drží v paměti a celé
/// přepisuje, takže by o změny odsud přišel. Přidané ve webu je zvlášť ve web.json.
/// </summary>
public sealed class Sidebar
{
    private sealed class Data
    {
        public List<string> Pinned { get; set; } = [];

        public List<SidebarSection> Sections { get; set; } = [];

        public List<ConnectionProfile> Connections { get; set; } = [];

        /// <summary>Jen z nastavení desktopu, do web.json se nezapisuje.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? FolderSizes { get; set; }

        /// <summary>Otisky serverů, kterým uživatel ve webu uvěřil, podle adresy a portu.</summary>
        public Dictionary<string, string> KnownHosts { get; set; } = [];
    }

    private readonly Lock _lock = new();
    private readonly string _desktopPath;
    private readonly string _ownPath;
    private readonly Data _own;
    private readonly Passwords _passwords;
    private readonly bool _shared;

    /// <param name="shared">Web na serveru: připojení nesmí vést na disk ani do souborů toho serveru.</param>
    public Sidebar(IConfiguration configuration, Passwords passwords, bool shared)
    {
        (_passwords, _shared) = (passwords, shared);
        string directory = configuration["DataDirectory"] is { Length: > 0 } custom ? custom : JsonStore.DataDirectory;
        _desktopPath = Path.Combine(directory, "settings.json");
        _ownPath = Path.Combine(directory, "web.json");
        _own = JsonStore.Load<Data>(_ownPath);
    }

    /// <summary>Počítat velikosti složek samo, podle nastavení desktopu.</summary>
    public bool FolderSizes => Desktop().FolderSizes != false;

    public SidebarView View()
    {
        lock (_lock)
        {
            Data desktop = Desktop();
            List<SectionView> sections = [];
            foreach (SidebarSection section in desktop.Sections)
            {
                sections.Add(new SectionView(section.Name, false, Merge(section.Folders, OwnSection(section.Name)?.Folders ?? [])));
            }
            foreach (SidebarSection section in _own.Sections.Where(s => desktop.Sections.All(d => d.Name != s.Name)))
            {
                sections.Add(new SectionView(section.Name, true, Merge([], section.Folders)));
            }
            return new SidebarView(Merge(desktop.Pinned, _own.Pinned), sections,
                [.. Servers(desktop).Select(s => new ServerView(s.Name, s.Profile.Kind, s.Own, s.Profile.Address, s.Profile.Port, s.Profile.User, s.Profile.PrivateKeyPath, s.Profile.Region, s.Profile.ProtectedSecret != null))],
                _passwords.CanStore, _shared);
        }
    }

    public bool HasServer(string name)
    {
        lock (_lock)
        {
            return Servers(Desktop()).Any(s => s.Name == name);
        }
    }

    /// <summary>Kopie připojení i s otiskem, kterému se věří. Jméno je takové, pod jakým je vidět ve webu.</summary>
    public ConnectionProfile Server(string? name)
    {
        lock (_lock)
        {
            ConnectionProfile p = Servers(Desktop()).FirstOrDefault(s => s.Name == name).Profile ?? throw Unknown(name);
            return new ConnectionProfile
            {
                Name = name!, Kind = p.Kind, Address = p.Address, Port = p.Port, User = p.User, PrivateKeyPath = p.PrivateKeyPath,
                Region = p.Region, ProtectedSecret = p.ProtectedSecret, HostFingerprint = _own.KnownHosts.GetValueOrDefault(Host(p)) ?? p.HostFingerprint
            };
        }
    }

    public void Trust(ConnectionProfile server, string fingerprint) => Change(() => _own.KnownHosts[Host(server)] = fingerprint);

    public void Pin(string path, string? section, bool pinned) => Change(() =>
    {
        List<string>? folders = section == null ? _own.Pinned : OwnSection(section)?.Folders;
        if (folders == null)
        {
            if (!pinned)
            {
                return;
            }
            section = SectionName(section);
            _own.Sections.Add(new SidebarSection { Name = section, Folders = folders = [] });
        }
        folders.RemoveAll(f => Same(f, path));
        if (pinned)
        {
            folders.Add(path);
        }
    });

    /// <summary>Založí, přejmenuje nebo posune sekci.</summary>
    public void SaveSection(SectionRequest request) => Change(() =>
    {
        SidebarSection? section = request.Name == null ? null : OwnSection(request.Name) ?? throw new ExplorerException(L.T("Tahle položka je z desktopu, uprav ji tam."));
        if (section == null || request.NewName != null && request.NewName.Trim() != section.Name)
        {
            string name = SectionName(request.NewName);
            if (_own.Sections.Concat(Desktop().Sections).Any(s => s.Name == name))
            {
                throw new ExplorerException(L.F($"„{name}“ už existuje."));
            }
            if (section == null)
            {
                _own.Sections.Add(section = new SidebarSection());
            }
            section.Name = name;
        }
        int index = _own.Sections.IndexOf(section) + Math.Sign(request.Move);
        if (request.Move != 0 && index >= 0 && index < _own.Sections.Count)
        {
            _own.Sections.Remove(section);
            _own.Sections.Insert(index, section);
        }
    });

    public void RemoveSection(string? name) => Change(() => _own.Sections.RemoveAll(s => s.Name == name));

    public void SaveServer(ServerRequest request) => Change(() =>
    {
        string address = (request.Address ?? "").Trim();
        string name = request.Name is { } typed && typed.Trim() != "" ? typed.Trim() : address;
        ConnectionProfile? profile = request.Original == null ? null
            : _own.Connections.Find(c => c.Name == request.Original) ?? throw new ExplorerException(L.T("Tahle položka je z desktopu, uprav ji tam."));
        if (!Enum.IsDefined(request.Kind) || address == "")
        {
            throw new ExplorerException(L.T("Vyplň adresu serveru."));
        }
        if (_shared && (request.Kind == ConnectionKind.Smb || !string.IsNullOrWhiteSpace(request.PrivateKeyPath)))
        {
            throw new ExplorerException(L.T("Tenhle druh připojení jde použít jen na vlastním počítači."));
        }
        if (request.Kind is ConnectionKind.Sftp or ConnectionKind.Ftp or ConnectionKind.Ftps && request.Port is < 1 or > 65535)
        {
            throw new ExplorerException(L.T("Port musí být číslo od 1 do 65535."));
        }
        if (request.Kind == ConnectionKind.S3 && !(Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) && uri.Scheme is "http" or "https"))
        {
            throw new ExplorerException(L.T("Adresa S3 musí začínat https:// nebo http://."));
        }
        if (request.Kind == ConnectionKind.Smb && (!address.StartsWith(@"\\", StringComparison.Ordinal) || address.Trim('\\').Split('\\', StringSplitOptions.RemoveEmptyEntries).Length < 2 || address.StartsWith(@"\\?", StringComparison.Ordinal) || address.StartsWith(@"\\.", StringComparison.Ordinal)))
        {
            throw new ExplorerException(L.T(@"K serveru přidej i jméno sdílení: \\server\sdílení."));
        }
        if (name.Contains(Places.Inside))
        {
            throw new ExplorerException(L.T("Název nesmí obsahovat znak |."));
        }
        if (Servers(Desktop()).Any(s => s.Profile != profile && s.Name == name))
        {
            throw new ExplorerException(L.F($"„{name}“ už existuje."));
        }
        // Uložené heslo patří ke konkrétnímu serveru a účtu. Po jejich změně by ho web poslal někomu jinému, proto se zeptá znovu.
        bool sameTarget = profile != null && (profile.Kind, profile.Address, profile.Port, profile.User) == (request.Kind, address, request.Port, (request.User ?? "").Trim());
        string? secret = !request.Remember || !_passwords.CanStore ? null
            : string.IsNullOrEmpty(request.Secret) && profile?.ProtectedSecret is { } stored ? (sameTarget ? stored : null) : _passwords.Protect(request.Secret ?? "");
        if (profile == null)
        {
            _own.Connections.Add(profile = new ConnectionProfile());
        }
        else if (profile.Name != name)
        {
            foreach (List<string> folders in _own.Sections.Select(s => s.Folders).Append(_own.Pinned))
            {
                string old = profile.Name + Places.Inside;
                for (int i = 0; i < folders.Count; i++)
                {
                    if (folders[i].StartsWith(old, StringComparison.Ordinal))
                    {
                        folders[i] = name + Places.Inside + folders[i][old.Length..];
                    }
                }
            }
        }
        (profile.Name, profile.Kind, profile.Address, profile.Port, profile.ProtectedSecret) = (name, request.Kind, address, request.Port, secret);
        profile.User = (request.User ?? "").Trim();
        profile.PrivateKeyPath = request.Kind == ConnectionKind.Sftp && request.PrivateKeyPath?.Trim() is { Length: > 0 } key ? key : null;
        profile.Region = request.Region?.Trim() is { Length: > 0 } region ? region : "us-east-1";
    });

    public void RemoveServer(string? name) => Change(() =>
    {
        if (_own.Connections.RemoveAll(c => c.Name == name) == 0)
        {
            throw new ExplorerException(L.T("Tahle položka je z desktopu, uprav ji tam."));
        }
    });

    public static ExplorerException Unknown(string? name) => new(L.F($"Server „{name}“ tu není. Možná byl přejmenovaný nebo odebraný."));

    private void Change(Action action)
    {
        lock (_lock)
        {
            action();
            JsonStore.Save(_ownPath, _own);
        }
    }

    private Data Desktop()
    {
        try
        {
            // Bez zálohy poškozeného souboru, kterou dělá JsonStore: do cizího nastavení se tu nesahá.
            return File.Exists(_desktopPath) ? JsonSerializer.Deserialize<Data>(File.ReadAllText(_desktopPath), DesktopOptions) ?? new Data() : new Data();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new Data();
        }
    }

    private static readonly JsonSerializerOptions DesktopOptions = new() { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    private SidebarSection? OwnSection(string name) => _own.Sections.Find(s => s.Name == name);

    private static string SectionName(string? name) => name?.Trim() is { Length: > 0 } text ? text : throw new ExplorerException(L.T("Vyplň název sekce."));

    private static IReadOnlyList<PinnedFolder> Merge(IEnumerable<string> desktop, IEnumerable<string> own)
    {
        List<PinnedFolder> all = [];
        foreach ((string path, bool mine) in desktop.Select(p => (p, false)).Concat(own.Select(p => (p, true))))
        {
            if (!all.Exists(a => Same(a.Path, path)))
            {
                all.Add(new PinnedFolder(FolderName(path), path, mine));
            }
        }
        return all;
    }

    /// <summary>Servery pod jedinečnými jmény, protože jméno je začátkem cesty.</summary>
    private IEnumerable<(string Name, ConnectionProfile Profile, bool Own)> Servers(Data desktop)
    {
        HashSet<string> used = [];
        foreach ((ConnectionProfile profile, bool own) in _own.Connections.Select(c => (c, true)).Concat(desktop.Connections.Select(c => (c, false))))
        {
            string basic = profile.Name.Replace(Places.Inside, ' ').Trim();
            string name = basic;
            for (int n = 2; !used.Add(name); n++)
            {
                name = $"{basic} ({n})";
            }
            yield return (name, profile, own);
        }
    }

    private static string FolderName(string path) => path.Split('\\', '/', Places.Inside).LastOrDefault(p => p != "") ?? path;

    private static bool Same(string a, string b) => a.Contains(Places.Inside) || b.Contains(Places.Inside)
        ? a == b
        : string.Equals(a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    private static string Host(ConnectionProfile profile) => $"{profile.Address.ToLowerInvariant()}:{profile.Port}";
}

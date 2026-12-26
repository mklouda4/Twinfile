using System.Collections.Concurrent;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Localization;
using Twinfile.Core.Storage;

namespace Twinfile.Web.Explorer;

public sealed record ConnectRequest(string? Name, string? Secret, string? Fingerprint);

/// <summary>Buď cesta, kde začít, nebo co je k připojení ještě potřeba.</summary>
public sealed record ConnectResult(string? Path = null, bool Password = false, string? Fingerprint = null, bool Changed = false, string? Message = null);

/// <summary>Cesta vede na server, ke kterému je potřeba se nejdřív připojit.</summary>
public sealed class NotConnectedException(string server) : IOException(L.F($"Server „{server}“ není připojený."))
{
    public string Server => server;
}

/// <summary>Otevřená spojení se servery. Drží se do konce webu, jako v desktopu do jeho zavření.</summary>
public sealed class Servers(Sidebar sidebar) : IAsyncDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<string, Location> _connected = new();
    private readonly ConcurrentBag<IFileSystem> _opened = [];
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Souborový systém serveru, nebo null, když takový server není.</summary>
    public IFileSystem? Find(string name)
    {
        if (_connected.TryGetValue(name, out Location? home))
        {
            // Sdílená složka se otevírá přímo cestou \\server\sdílení, pod jménem nic nemá.
            return home.FileSystem is LocalFileSystem ? null : home.FileSystem;
        }
        return sidebar.HasServer(name) ? throw new NotConnectedException(name) : null;
    }

    public async Task<ConnectResult> ConnectAsync(ConnectRequest request, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            ConnectionProfile profile = sidebar.Server(request.Name);
            if (_connected.TryGetValue(profile.Name, out Location? home))
            {
                return new ConnectResult(Places.Format(home.FileSystem, home.Path));
            }
            if (request.Fingerprint is { Length: > 0 } fingerprint)
            {
                sidebar.Trust(profile, fingerprint);
                profile.HostFingerprint = fingerprint;
            }
            bool anonymous = profile.PrivateKeyPath != null || (profile.Kind == ConnectionKind.Smb && profile.User == "");
            if (request.Secret == null && profile.ProtectedSecret == null && !anonymous)
            {
                return new ConnectResult(Password: true);
            }
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(Timeout);
            try
            {
                home = await Task.Run(() => Connections.OpenAsync(profile, request.Secret, timeout.Token), timeout.Token);
            }
            catch (UnknownHostKeyException ex)
            {
                return new ConnectResult(Fingerprint: ex.Fingerprint, Changed: ex.Changed, Message: ex.Message);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new ExplorerException(L.T("Server neodpověděl včas."));
            }
            _connected[profile.Name] = home;
            if (home.FileSystem is not LocalFileSystem)
            {
                _opened.Add(home.FileSystem);
            }
            return new ConnectResult(Places.Format(home.FileSystem, home.Path));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Příště se připojí znovu. Staré spojení se nezavírá, může po něm ještě běžet kopírování.</summary>
    public void Forget(string? name)
    {
        if (name != null)
        {
            _connected.TryRemove(name, out _);
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (IFileSystem fs in _opened)
        {
            await fs.DisposeAsync();
        }
    }
}

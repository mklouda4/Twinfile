using System.Collections.Concurrent;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Localization;
using Twinfile.Core.Storage;

namespace Twinfile.Web.Explorer;

public sealed record DisconnectRequest(string? Name, bool Force);

/// <summary>Bez výslovného souhlasu se neodpojí, když se serverem něco pracuje; vrátí se, co by se přerušilo.</summary>
public sealed record DisconnectResult(IReadOnlyList<string> Busy);

public sealed record ConnectRequest(string? Name, string? Secret, string? Fingerprint);

/// <summary>Buď cesta, kde začít, nebo co je k připojení ještě potřeba.</summary>
public sealed record ConnectResult(string? Path = null, bool Password = false, string? Fingerprint = null, bool Changed = false, string? Message = null);

/// <summary>Cesta vede na server, ke kterému je potřeba se nejdřív připojit.</summary>
public sealed class NotConnectedException(string server) : IOException(L.F($"Server „{server}“ není připojený."))
{
    public string Server => server;
}

/// <summary>Otevřená spojení se servery. Drží se do odpojení nebo do konce webu.</summary>
public sealed class Servers(Sidebar sidebar, Passwords passwords) : IAsyncDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<string, Location> _connected = new();
    private readonly ConcurrentDictionary<IFileSystem, bool> _opened = new();
    private readonly ConcurrentDictionary<Work, bool> _working = new();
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
            string? secret = request.Secret ?? (profile.ProtectedSecret is { } stored ? passwords.Unprotect(stored) : null);
            profile.ProtectedSecret = null;
            if (secret == null && !Connections.IsAnonymous(profile))
            {
                return new ConnectResult(Password: true);
            }
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(Timeout);
            try
            {
                home = await Task.Run(() => Connections.OpenAsync(profile, secret, timeout.Token), timeout.Token);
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
                _opened[home.FileSystem] = true;
            }
            return new ConnectResult(Places.Format(home.FileSystem, home.Path));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Práce se serverem, kterou by odpojení přerušilo. Po dokončení se uvolní.</summary>
    public sealed class Work : IDisposable
    {
        private readonly Servers _owner;
        private readonly CancellationTokenSource _stop;

        internal Work(Servers owner, string title, IReadOnlyList<IFileSystem> uses, CancellationToken ct)
        {
            (_owner, Title, Uses) = (owner, title, uses);
            _stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Token = _stop.Token;
            owner._working[this] = true;
        }

        public string Title { get; }

        public IReadOnlyList<IFileSystem> Uses { get; }

        public CancellationToken Token { get; }

        internal void Stop()
        {
            try
            {
                _stop.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Mezitím skončila sama.
            }
        }

        public void Dispose()
        {
            _owner._working.TryRemove(this, out _);
            _stop.Dispose();
        }
    }

    public Work Use(string title, CancellationToken ct, params IReadOnlyList<IFileSystem> uses) => new(this, title, uses, ct);

    public bool IsConnected(string name) => _connected.ContainsKey(name);

    public async Task<DisconnectResult> DisconnectAsync(DisconnectRequest request, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (request.Name == null || !_connected.TryGetValue(request.Name, out Location? home))
            {
                return new DisconnectResult([]);
            }
            IFileSystem server = home.FileSystem;
            Work[] Working() => [.. _working.Keys.Where(w => w.Uses.Contains(server))];
            if (server is not LocalFileSystem && Working() is { Length: > 0 } working)
            {
                if (!request.Force)
                {
                    return new DisconnectResult([.. working.Select(w => w.Title)]);
                }
                foreach (Work work in working)
                {
                    work.Stop();
                }
                // Přerušené kopírování po sobě na serveru ještě uklízí nedokončený soubor.
                for (int i = 0; i < 100 && Working().Length > 0; i++)
                {
                    await Task.Delay(100, CancellationToken.None);
                }
            }
            _connected.TryRemove(request.Name, out _);
            if (_opened.TryRemove(server, out _))
            {
                await Task.Run(async () => await server.DisposeAsync(), CancellationToken.None);
            }
            return new DisconnectResult([]);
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
        foreach (IFileSystem fs in _opened.Keys)
        {
            await fs.DisposeAsync();
        }
    }
}

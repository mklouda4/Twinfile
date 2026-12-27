using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Twinfile.Core.Tests;

/// <summary>Malý server FTP v paměti, na přání s TLS. Heslo je vždy „test“.</summary>
internal sealed class FakeFtp : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

    private readonly CancellationTokenSource _stop = new();

    private readonly X509Certificate2? _certificate;

    private readonly X509Certificate2? _otherCertificate;

    private int _connections;

    /// <summary>Datová spojení předloží jiný certifikát, jako když je převezme útočník.</summary>
    public bool SwapDataCertificate { get; set; }

    public ConcurrentDictionary<string, (byte[] Content, DateTime Time)> Files { get; } = new();

    public ConcurrentDictionary<string, bool> Folders { get; } = new() { ["/"] = true };

    /// <summary>Odkazy na složky: cesta odkazu → cíl.</summary>
    public ConcurrentDictionary<string, string> Links { get; } = new();

    public ConcurrentQueue<string> Commands { get; } = new();

    /// <summary>Bez MLSD zná jen LIST jako starší servery.</summary>
    public bool MachineListing { get; init; } = true;

    public int MaxConnections { get; init; } = 100;

    /// <summary>Jako servery na Windows: přes existující soubor přejmenovat nejde.</summary>
    public bool RenameRefusesExisting { get; init; }

    /// <summary>Přenos skončí v půlce a server ohlásí chybu.</summary>
    public bool BreakTransfers { get; set; }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public int Connections => _connections;

    public string? Fingerprint => _certificate?.GetCertHashString(HashAlgorithmName.SHA256);

    public FakeFtp(bool tls = false)
    {
        if (tls)
        {
            (_certificate, _otherCertificate) = (Create(), Create());
        }
        _listener.Start();
        _ = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client = await _listener.AcceptTcpClientAsync(_stop.Token);
                _ = Task.Run(() => ServeAsync(client));
            }
        });
    }

    private static X509Certificate2 Create()
    {
        using RSA key = RSA.Create(2048);
        using X509Certificate2 made = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
    }

    public void Add(string path, string content, DateTime? time = null)
    {
        for (string folder = Parent(path); folder != "/"; folder = Parent(folder))
        {
            Folders[folder] = true;
        }
        Files[path] = (Encoding.UTF8.GetBytes(content), time ?? new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc));
    }

    public string Text(string path) => Encoding.UTF8.GetString(Files[path].Content);

    private static string Parent(string path) => path.LastIndexOf('/') is > 0 and int i ? path[..i] : "/";

    private string Real(string path)
    {
        foreach ((string link, string target) in Links)
        {
            if (path == link || path.StartsWith(link + "/", StringComparison.Ordinal))
            {
                return target + path[link.Length..];
            }
        }
        return path;
    }

    private async Task ServeAsync(TcpClient tcp)
    {
        int now = Interlocked.Increment(ref _connections);
        Stream stream = tcp.GetStream();
        TcpListener? data = null;
        try
        {
            StringBuilder line = new();
            string cwd = "/", from = "";
            bool secureData = false, encrypted = false;
            if (now > MaxConnections)
            {
                await Say("421 Too many connections");
                return;
            }
            await Say("220 ready");
            while (await ReadLineAsync() is { } text)
            {
                string command = text.Split(' ')[0].ToUpperInvariant();
                string argument = text.Length > command.Length ? text[(command.Length + 1)..] : "";
                Commands.Enqueue(text);
                string path = argument.StartsWith('/') ? argument : argument == "" ? cwd : (cwd == "/" ? "/" : cwd + "/") + argument;
                path = path.Length > 1 ? path.TrimEnd('/') : path;
                string real = Real(path);
                switch (command)
                {
                case "AUTH" when _certificate != null:
                    await Say("234 go");
                    SslStream tls = new(stream);
                    await tls.AuthenticateAsServerAsync(_certificate);
                    (stream, encrypted) = (tls, true);
                    break;
                case "PBSZ": await Say("200 ok"); break;
                case "PROT": secureData = argument == "P"; await Say("200 ok"); break;
                case "USER": await Say(_certificate != null && !encrypted ? "530 TLS required" : "331 password"); break;
                case "PASS": await Say(argument is "test" or "anonymous@" ? "230 in" : "530 Login incorrect"); break;
                case "FEAT": await Say("211-Features:\r\n UTF8\r\n SIZE\r\n EPSV\r\n" + (MachineListing ? " MLST type*;size*;modify*;\r\n MFMT\r\n" : "") + "211 End"); break;
                case "SYST": await Say("215 UNIX Type: L8"); break;
                case "TYPE" or "OPTS" or "NOOP": await Say("200 ok"); break;
                case "QUIT": await Say("221 bye"); return;
                case "PWD": await Say($"257 \"{cwd}\" is current"); break;
                case "CWD":
                    if (Folders.ContainsKey(real)) { cwd = path; await Say("250 ok"); }
                    else await Say("550 No such directory");
                    break;
                case "EPSV":
                    data?.Stop();
                    data = new TcpListener(IPAddress.Loopback, 0);
                    data.Start();
                    await Say($"229 Entering (|||{((IPEndPoint)data.LocalEndpoint).Port}|)");
                    break;
                case "SIZE": await Say(Files.TryGetValue(real, out var sized) ? $"213 {sized.Content.Length}" : "550 No such file"); break;
                case "MLST" when MachineListing: await Say(Fact(path) is { } fact ? $"250-Listing\r\n {fact[..fact.IndexOf("; ", StringComparison.Ordinal)]}; {path}\r\n250 End" : "550 No such file"); break;
                case "MFMT" when MachineListing:
                    string[] parts = argument.Split(' ', 2);
                    if (!Files.TryGetValue(Real(parts[1]), out var changed)) { await Say("550 No such file"); break; }
                    Files[Real(parts[1])] = (changed.Content, DateTime.ParseExact(parts[0][..14], "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal));
                    await Say("213 ok");
                    break;
                case "MLSD" when MachineListing:
                    await Transfer(s => s.WriteAsync(Encoding.UTF8.GetBytes(string.Concat(Children(Real(cwd)).Select(c => Fact(c) + "\r\n")))).AsTask());
                    break;
                case "LIST":
                    await Transfer(s => s.WriteAsync(Encoding.UTF8.GetBytes(string.Concat(Children(Real(cwd)).Select(c => Row(c) + "\r\n")))).AsTask());
                    break;
                case "RETR":
                    if (!Files.TryGetValue(real, out var file)) { await Say("550 No such file"); break; }
                    await Transfer(s => s.WriteAsync(BreakTransfers ? file.Content.AsMemory(0, file.Content.Length / 2) : file.Content).AsTask());
                    break;
                case "STOR":
                    if (!Folders.ContainsKey(Parent(real))) { await Say("553 No such directory"); break; }
                    await Transfer(async s =>
                    {
                        MemoryStream content = new();
                        await s.CopyToAsync(content);
                        Files[real] = (content.ToArray(), DateTime.UtcNow);
                    });
                    break;
                case "DELE": await Say(Links.TryRemove(path, out _) || Files.TryRemove(real, out _) ? "250 ok" : "550 Not a plain file"); break;
                case "MKD": await Say(!Files.ContainsKey(real) && Folders.ContainsKey(Parent(real)) && Folders.TryAdd(real, true) ? $"257 \"{path}\" created" : "550 Cannot create"); break;
                case "RMD": await Say(Links.ContainsKey(path) || Children(real).Any() || !Folders.TryRemove(real, out _) ? "550 Cannot remove" : "250 ok"); break;
                case "RNFR": from = path; await Say(Exists(path) ? "350 go on" : "550 No such file"); break;
                case "RNTO":
                    if (RenameRefusesExisting && Exists(path)) { await Say("550 File exists"); break; }
                    if (Links.TryRemove(from, out string? target)) Links[path] = target;
                    else if (Files.TryRemove(Real(from), out var moved)) Files[real] = moved;
                    else
                    {
                        foreach (string folder in Folders.Keys.Where(f => f == from || f.StartsWith(from + "/"))) { Folders.TryRemove(folder, out _); Folders[path + folder[from.Length..]] = true; }
                        foreach (string f in Files.Keys.Where(f => f.StartsWith(from + "/"))) { Files.TryRemove(f, out var inner); Files[path + f[from.Length..]] = inner; }
                    }
                    await Say("250 ok");
                    break;
                default: await Say("502 not implemented"); break;
                }
            }

            async Task Transfer(Func<Stream, Task> work)
            {
                await Say("150 opening");
                using TcpClient connection = await data!.AcceptTcpClientAsync(_stop.Token);
                Stream s = connection.GetStream();
                if (secureData)
                {
                    SslStream secure = new(s);
                    try
                    {
                        await secure.AuthenticateAsServerAsync(SwapDataCertificate ? _otherCertificate! : _certificate!).WaitAsync(TimeSpan.FromSeconds(1));
                    }
                    catch (Exception ex) when (ex is TimeoutException or IOException or System.Security.Authentication.AuthenticationException)
                    {
                        await Say("425 TLS handshake failed");
                        return;
                    }
                    s = secure;
                }
                await work(s);
                if (s is SslStream ssl) await ssl.ShutdownAsync();
                await s.DisposeAsync();
                await Say(BreakTransfers ? "426 Connection broken" : "226 done");
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
        }
        finally
        {
            Interlocked.Decrement(ref _connections);
            data?.Stop();
            tcp.Dispose();
        }

        Task Say(string reply) => stream.WriteAsync(Encoding.UTF8.GetBytes(reply + "\r\n")).AsTask();

        async Task<string?> ReadLineAsync()
        {
            List<byte> bytes = [];
            byte[] one = new byte[1];
            while (await stream.ReadAsync(one, _stop.Token) == 1)
            {
                if (one[0] == '\n') return Encoding.UTF8.GetString([.. bytes]).TrimEnd('\r');
                bytes.Add(one[0]);
            }
            return null;
        }
    }

    private bool Exists(string path) => Links.ContainsKey(path) || Files.ContainsKey(Real(path)) || Folders.ContainsKey(Real(path));

    private IEnumerable<string> Children(string folder) => Files.Keys.Concat(Folders.Keys).Concat(Links.Keys).Where(p => p != "/" && Parent(p) == folder).Order();

    /// <summary>Odkaz na složku se tváří jako složka, tak to dělá třeba Pure-FTPd.</summary>
    private string? Fact(string path) => Files.TryGetValue(Real(path), out var file) ? $"type=file;size={file.Content.Length};modify={file.Time:yyyyMMddHHmmss}; {path[(path.LastIndexOf('/') + 1)..]}"
        : Folders.ContainsKey(Real(path)) ? $"type=dir;modify=20240506070809; {path[(path.LastIndexOf('/') + 1)..]}" : null;

    private string Row(string path)
    {
        string name = path[(path.LastIndexOf('/') + 1)..];
        return Links.TryGetValue(path, out string? target) ? $"lrwxrwxrwx   1 u g        5 May  6  2024 {name} -> {target}"
            : Files.TryGetValue(path, out var file) ? $"-rw-r--r--   1 u g {file.Content.Length,8} May  6  2024 {name}" : $"drwxr-xr-x   2 u g     4096 May  6  2024 {name}";
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        _certificate?.Dispose();
        _otherCertificate?.Dispose();
    }
}

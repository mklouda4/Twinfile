using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentFTP;
using FluentFTP.Exceptions;
using Twinfile.Core.Localization;

namespace Twinfile.Core.FileSystems;

/// <summary>
/// Spojení s jedním serverem FTP. Jedno spojení zvládne jen jednu věc naráz, takže se při kopírování otevírají další,
/// aby šla mezitím procházet složka nebo kopírovat v rámci serveru.
/// </summary>
internal sealed class FtpPool(FtpOptions options) : IAsyncDisposable
{
	private const int MaxConnections = 4;

	/// <summary>Po téhle době nečinnosti se spojení před použitím ověří. Servery ho rády samy zavírají.</summary>
	private static readonly TimeSpan CheckAfter = TimeSpan.FromSeconds(10);

	private readonly SemaphoreSlim _slots = new(MaxConnections, MaxConnections);

	private readonly ConcurrentStack<(AsyncFtpClient Client, long Since)> _idle = new();

	private readonly ConcurrentDictionary<AsyncFtpClient, bool> _open = new();

	private volatile bool _disposed;

	/// <summary>Spojení, u kterých přenos dat předložil cizí certifikát.</summary>
	private readonly ConcurrentDictionary<AsyncFtpClient, bool> _untrusted = new();

	/// <summary>Kolik spojení server odmítl. O tolik míň se jich drží.</summary>
	private int _refused;

	public TimeSpan WaitLimit { get; init; } = TimeSpan.FromSeconds(60);

	public async Task<AsyncFtpClient> RentAsync(CancellationToken ct)
	{
		while (true)
		{
			ObjectDisposedException.ThrowIf(_disposed, this);
			if (!await _slots.WaitAsync(WaitLimit, ct))
			{
				throw new IOException(L.T("Server FTP nedovolí tolik spojení najednou."));
			}
			try
			{
				while (_idle.TryPop(out (AsyncFtpClient Client, long Since) idle))
				{
					if (Stopwatch.GetElapsedTime(idle.Since) < CheckAfter || await IsAliveAsync(idle.Client, ct))
					{
						return idle.Client;
					}
					await DropAsync(idle.Client);
				}
				return await ConnectAsync(ct);
			}
			catch (Exception ex) when (ex is FtpException or IOException or TimeoutException or SocketException && !_open.IsEmpty && _refused < MaxConnections - 1)
			{
				// Další spojení server nechce. Místo se nevrací a počká se, až se uvolní některé z otevřených.
				Interlocked.Increment(ref _refused);
			}
			catch
			{
				_slots.Release();
				throw;
			}
		}
	}

	public void Return(AsyncFtpClient client)
	{
		_idle.Push((client, Stopwatch.GetTimestamp()));
		// Nic se neděje, příště to jde s víc spojeními zkusit znovu.
		int refused = _idle.Count == _open.Count ? Interlocked.Exchange(ref _refused, 0) : 0;
		_slots.Release(refused + 1);
		if (_disposed)
		{
			_ = CloseIdleAsync();
		}
	}

	/// <summary>Spojení v nejasném stavu, třeba po přerušeném přenosu, se zahodí.</summary>
	public async ValueTask DiscardAsync(AsyncFtpClient client)
	{
		await DropAsync(client);
		_slots.Release();
	}

	/// <summary>Skončila práce proto, že přenos dat předložil jiný certifikát než přihlášení?</summary>
	public bool IsUntrusted(AsyncFtpClient client)
	{
		return _untrusted.ContainsKey(client);
	}

	private static async Task<bool> IsAliveAsync(AsyncFtpClient client, CancellationToken ct)
	{
		try
		{
			return client.IsConnected && (await client.Execute("NOOP", ct)).Success;
		}
		catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
		{
			return false;
		}
	}

	private async Task<AsyncFtpClient> ConnectAsync(CancellationToken ct)
	{
		AsyncFtpClient client = new(options.Host, options.User == "" ? "anonymous" : options.User, options.User == "" ? "anonymous@" : options.Password ?? "", options.Port);
		// Windows ani čeština v názvech bez UTF-8 neprojdou a hodně serverů ho používá, i když to neohlásí.
		client.Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
		client.Config.EncryptionMode = !options.Encrypted ? FtpEncryptionMode.None : options.Port == 990 ? FtpEncryptionMode.Implicit : FtpEncryptionMode.Explicit;
		client.Config.DataConnectionEncryption = true;
		client.Config.DataConnectionType = FtpDataConnectionType.AutoPassive;
		client.Config.SelfConnectMode = FtpSelfConnectMode.Never;
		client.Config.TimeConversion = FtpDate.UTC;
		// Odmítala by i obyčejná jména jako „a%20b.txt“. Konec řádku, kterým jde podstrčit příkaz, hlídá FtpFileSystem.
		client.Config.SanitizeUrlEncoding = false;
		client.Config.ConnectTimeout = client.Config.DataConnectionConnectTimeout = 15000;
		client.Config.ReadTimeout = client.Config.DataConnectionReadTimeout = (int)options.ReadTimeout.TotalMilliseconds;
		// Volá se i pro datová spojení, když předloží jiný certifikát, než jaký prošel při přihlášení.
		string? rejected = null;
		client.ValidateCertificate += (_, e) =>
		{
			if (e.PolicyErrors == SslPolicyErrors.None)
			{
				e.Accept = true;
				return;
			}
			using X509Certificate2 certificate = new(e.Certificate);
			string fingerprint = Convert.ToHexString(certificate.GetCertHash(HashAlgorithmName.SHA256));
			e.Accept = fingerprint == options.KnownFingerprint;
			if (!e.Accept)
			{
				rejected = fingerprint;
				_untrusted[client] = true;
			}
		};
		_open[client] = true;
		try
		{
			await client.Connect(ct);
			ObjectDisposedException.ThrowIf(_disposed, this);
			return client;
		}
		catch (Exception ex)
		{
			await DropAsync(client);
			if (rejected != null)
			{
				throw UnknownHostKeyException.ForCertificate(options.Host, rejected, options.KnownFingerprint != null);
			}
			if (ex is FtpSecurityNotAvailableException)
			{
				throw new IOException(L.T("Server nenabízí šifrované spojení (FTPS)."), ex);
			}
			if (ex is FtpAuthenticationException)
			{
				throw new IOException(L.F($"Server odmítl přihlášení: {FtpFileSystem.Readable(ex).Message}"), ex);
			}
			throw;
		}
	}

	private async ValueTask DropAsync(AsyncFtpClient client)
	{
		_open.TryRemove(client, out _);
		_untrusted.TryRemove(client, out _);
		try
		{
			await client.DisposeAsync();
		}
		catch (Exception)
		{
			// Rozloučení se nepovedlo, spojení ale stejně končí.
		}
	}

	private async Task CloseIdleAsync()
	{
		while (_idle.TryPop(out (AsyncFtpClient Client, long Since) idle))
		{
			await DropAsync(idle.Client);
		}
	}

	public async ValueTask DisposeAsync()
	{
		_disposed = true;
		await CloseIdleAsync();
		foreach (AsyncFtpClient client in _open.Keys)
		{
			await DropAsync(client);
		}
	}
}

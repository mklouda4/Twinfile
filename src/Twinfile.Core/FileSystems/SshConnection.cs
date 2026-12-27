using System;
using System.Threading;
using System.Threading.Tasks;
using Renci.SshNet;

namespace Twinfile.Core.FileSystems;

/// <summary>Společné přihlášení a kontrola otisku serveru pro SFTP i terminál.</summary>
internal static class SshConnection
{
	public static async Task<T> ConnectAsync<T>(SftpOptions options, Func<ConnectionInfo, T> create, CancellationToken ct) where T : BaseClient
	{
		AuthenticationMethod authentication;
		if (string.IsNullOrEmpty(options.PrivateKeyPath))
		{
			authentication = new PasswordAuthenticationMethod(options.User, options.Password ?? "");
		}
		else
		{
			PrivateKeyFile key = string.IsNullOrEmpty(options.Password)
				? new PrivateKeyFile(options.PrivateKeyPath)
				: new PrivateKeyFile(options.PrivateKeyPath, options.Password);
			authentication = new PrivateKeyAuthenticationMethod(options.User, key);
		}
		T client = create(new ConnectionInfo(options.Host, options.Port, options.User, authentication)
		{
			Timeout = TimeSpan.FromSeconds(15)
		});
		client.KeepAliveInterval = TimeSpan.FromSeconds(30);
		string? seen = null;
		client.HostKeyReceived += (_, e) =>
		{
			seen = e.FingerPrintSHA256;
			e.CanTrust = seen == options.KnownFingerprint;
		};
		try
		{
			await client.ConnectAsync(ct);
			return client;
		}
		catch (Exception) when (seen != null && seen != options.KnownFingerprint)
		{
			client.Dispose();
			throw UnknownHostKeyException.ForKey(options.Host, seen, options.KnownFingerprint != null);
		}
		catch
		{
			client.Dispose();
			throw;
		}
	}
}

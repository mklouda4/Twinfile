using System;
using System.Threading;
using System.Threading.Tasks;
using Twinfile.Core.Storage;

namespace Twinfile.Core.FileSystems;

/// <summary>Připojení k uloženému serveru, společné pro desktop i web.</summary>
public static class Connections
{
	/// <summary>Jde se připojit bez hesla, takže se na něj není třeba ptát?</summary>
	public static bool IsAnonymous(ConnectionProfile profile)
	{
		return profile.PrivateKeyPath != null || (profile.User == "" && profile.Kind is ConnectionKind.Smb or ConnectionKind.Ftp or ConnectionKind.Ftps);
	}

	/// <summary>Adresa se dá vložit i z prohlížeče, tedy ftp://server/.</summary>
	private static string FtpHost(string address)
	{
		return address.Contains("://") && Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) ? uri.Host : address.TrimEnd('/');
	}

	/// <summary>Připojí se a vrátí složku, kde se začíná. Bez zadaného hesla použije uložené.</summary>
	public static async Task<Location> OpenAsync(ConnectionProfile profile, string? secret, CancellationToken ct)
	{
		if (secret == null && profile.ProtectedSecret != null)
		{
			secret = Secrets.Unprotect(profile.ProtectedSecret);
		}
		switch (profile.Kind)
		{
		case ConnectionKind.Smb:
			if (OperatingSystem.IsWindows() && profile.User != "")
			{
				await SmbConnection.ConnectAsync(profile.Address, profile.User, secret);
			}
			return new Location(LocalFileSystem.Instance, profile.Address);
		case ConnectionKind.S3:
			S3FileSystem s3 = new S3FileSystem(new S3Options(profile.Address, profile.User, secret ?? "", profile.Region), profile.Name);
			try
			{
				await s3.ListAsync("/", ct);
			}
			catch
			{
				await s3.DisposeAsync();
				throw;
			}
			return new Location(s3, "/");
		case ConnectionKind.Ftp:
		case ConnectionKind.Ftps:
			FtpFileSystem ftp = await FtpFileSystem.ConnectAsync(new FtpOptions(FtpHost(profile.Address), profile.Port, profile.User, secret, profile.Kind == ConnectionKind.Ftps, profile.HostFingerprint), profile.Name, ct);
			return new Location(ftp, ftp.Home);
		default:
			SftpFileSystem sftp = await SftpFileSystem.ConnectAsync(new SftpOptions(profile.Address, profile.Port, profile.User, secret, profile.PrivateKeyPath, profile.HostFingerprint), profile.Name, ct);
			return new Location(sftp, sftp.Home);
		}
	}
}

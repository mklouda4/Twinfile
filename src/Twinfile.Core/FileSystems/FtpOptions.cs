using System;

namespace Twinfile.Core.FileSystems;

/// <param name="Encrypted">FTPS. Bez šifrování se server v žádném případě nepoužije, heslo by šlo po síti čitelně.</param>
public sealed record FtpOptions(string Host, int Port, string User, string? Password, bool Encrypted, string? KnownFingerprint)
{
	/// <summary>Jak dlouho se čeká na odpověď serveru.</summary>
	public TimeSpan ReadTimeout { get; init; } = TimeSpan.FromSeconds(30);
}

using System;
using Twinfile.Core.Localization;

namespace Twinfile.Core.FileSystems;

public sealed class UnknownHostKeyException : Exception
{
	private UnknownHostKeyException(string message, string fingerprint, bool changed) : base(message)
	{
		(Fingerprint, Changed) = (fingerprint, changed);
	}

	public static UnknownHostKeyException ForKey(string host, string fingerprint, bool changed)
	{
		return new UnknownHostKeyException(changed ? L.F($"Klíč serveru {host} se změnil! Může jít o přeinstalaci, ale i o podvržený server.") : L.F($"Server {host} zatím neznáme."), fingerprint, changed);
	}

	/// <summary>Certifikát FTPS, za který neručí žádná známá autorita, třeba vlastní z NASu.</summary>
	public static UnknownHostKeyException ForCertificate(string host, string fingerprint, bool changed)
	{
		return new UnknownHostKeyException(changed ? L.F($"Certifikát serveru {host} se změnil! Může jít o obnovu, ale i o podvržený server.") : L.F($"Za certifikát serveru {host} neručí žádná známá autorita."), fingerprint, changed);
	}

	public string Fingerprint { get; }

	public bool Changed { get; }
}

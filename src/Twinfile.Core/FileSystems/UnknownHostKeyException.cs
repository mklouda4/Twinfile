using System;
using Twinfile.Core.Localization;

namespace Twinfile.Core.FileSystems;

public sealed class UnknownHostKeyException(string host, string fingerprint, bool changed) : Exception(changed ? L.F($"Klíč serveru {host} se změnil! Může jít o přeinstalaci, ale i o podvržený server.") : L.F($"Server {host} zatím neznáme."))
{
	public string Fingerprint => fingerprint;

	public bool Changed => changed;
}

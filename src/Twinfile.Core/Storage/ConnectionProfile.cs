namespace Twinfile.Core.Storage;

public sealed class ConnectionProfile
{
	public string Name { get; set; } = "";

	public ConnectionKind Kind { get; set; }

	public string Address { get; set; } = "";

	public int Port { get; set; } = 22;

	public string User { get; set; } = "";

	public string? PrivateKeyPath { get; set; }

	public string Region { get; set; } = "us-east-1";

	public string? ProtectedSecret { get; set; }

	public string? HostFingerprint { get; set; }
}

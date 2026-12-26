namespace Twinfile.Core.FileSystems;

public sealed record SftpOptions(string Host, int Port, string User, string? Password, string? PrivateKeyPath, string? KnownFingerprint);

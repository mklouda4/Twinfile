using Twinfile.Core.FileSystems;

namespace Twinfile.Core.Operations;

public sealed record SearchHit(FileEntry Entry, string Directory, string? Line);

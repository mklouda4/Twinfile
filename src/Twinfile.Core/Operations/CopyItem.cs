using Twinfile.Core.FileSystems;

namespace Twinfile.Core.Operations;

public sealed record CopyItem(Location Source, FileEntry Entry, Location TargetDirectory, string TargetName);

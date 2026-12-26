using System;

namespace Twinfile.Core.FileSystems;

public sealed record FileEntry(string Name, string Path, bool IsDirectory, long Size, DateTime ModifiedUtc, bool IsHidden = false, bool IsLink = false);

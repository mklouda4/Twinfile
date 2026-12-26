using System;
using System.Linq;

namespace Twinfile.Core.FileSystems;

public static class Archives
{
	public static IFileSystem? TryOpen(string path)
	{
		if (Is(new string[3] { ".zip", ".jar", ".nupkg" }))
		{
			return new ZipFileSystem(path);
		}
		if (Is(new string[3] { ".tar", ".tar.gz", ".tgz" }))
		{
			return new TarFileSystem(path);
		}
		if (Is(new string[2] { ".7z", ".rar" }))
		{
			return new PackedFileSystem(path);
		}
		return null;
		bool Is(params string[] extensions)
		{
			return extensions.Any((string e) => path.EndsWith(e, StringComparison.OrdinalIgnoreCase));
		}
	}
}

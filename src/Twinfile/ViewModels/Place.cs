using System.IO;
using Twinfile.Core.FileSystems;

namespace Twinfile.App.ViewModels;

public sealed record Place(Location Location, Place? Owner = null, string? OwnerItem = null)
{
	public string Display
	{
		get
		{
			if ((object)Owner == null)
			{
				return ((Location.FileSystem is LocalFileSystem) ? "" : (Location.FileSystem.DisplayName + ":")) + Location.Path;
			}
			IFileSystem fileSystem = Owner.Location.FileSystem;
			bool flag = ((fileSystem is LocalFileSystem || fileSystem is ZipFileSystem) ? true : false);
			return flag ? (Owner.Display.TrimEnd(new char[2] { '/', '\\' }) + Path.DirectorySeparatorChar + OwnerItem + Location.Path) : (OwnerItem + Location.Path);
		}
	}
}

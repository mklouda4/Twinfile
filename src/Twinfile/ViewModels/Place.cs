using System.IO;
using Twinfile.Core.FileSystems;

namespace Twinfile.App.ViewModels;

public sealed record Place(Location Location, Place? Owner = null, string? OwnerItem = null)
{
	/// <summary>Server, na kterém místo leží, i když je uvnitř archivu. Na disku null.</summary>
	public IFileSystem? Server
	{
		get
		{
			IFileSystem root = Owner?.Server ?? Location.FileSystem;
			return Owner is { Server: null } || root is LocalFileSystem || root.ArchivePath != null ? null : root;
		}
	}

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

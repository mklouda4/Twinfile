using System.Collections.Generic;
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

	/// <summary>Cesta po jednotlivých složkách od kořene až sem, na každou jde kliknout.</summary>
	public IReadOnlyList<PathPart> Parts
	{
		get
		{
			IFileSystem fs = Location.FileSystem;
			char separator = fs is LocalFileSystem ? Path.DirectorySeparatorChar : '/';
			List<PathPart> own = [];
			for (string? path = Location.Path; !string.IsNullOrEmpty(path); path = fs.GetParent(path))
			{
				bool isRoot = string.IsNullOrEmpty(fs.GetParent(path));
				string text = !isRoot ? path.TrimEnd('/', '\\')[(path.TrimEnd('/', '\\').LastIndexOfAny(fs is LocalFileSystem ? ['/', '\\'] : ['/']) + 1)..]
					: Owner != null ? OwnerItem ?? fs.DisplayName
					: fs is LocalFileSystem ? path
					: fs.DisplayName + ":" + path;
				own.Insert(0, new PathPart(text, separator, this with { Location = Location with { Path = path } }));
			}
			return Owner == null ? own : [.. Owner.Parts, .. own];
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

/// <param name="Separator">Čím se oddělí od předchozí složky.</param>
public sealed record PathPart(string Text, char Separator, Place Place);

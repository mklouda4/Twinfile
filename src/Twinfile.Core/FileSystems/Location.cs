namespace Twinfile.Core.FileSystems;

public sealed record Location(IFileSystem FileSystem, string Path)
{
	public Location Child(string name)
	{
		return this with
		{
			Path = FileSystem.Combine(Path, name)
		};
	}
}

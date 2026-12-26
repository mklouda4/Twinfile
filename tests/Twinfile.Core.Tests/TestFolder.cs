using System.Diagnostics;
using Twinfile.Core.FileSystems;

namespace Twinfile.Core.Tests;

/// <summary>Dočasná složka, která se po testu smaže.</summary>
internal sealed class TestFolder : IDisposable
{
	public static readonly DateTime Time = new(2024, 5, 17, 10, 30, 20, DateTimeKind.Utc);

	private readonly List<string> _links = [];

	public string Root { get; } = Directory.CreateTempSubdirectory("Twinfile ž ").FullName;

	public string this[string relative] => Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));

	public string Write(string relative, string text, DateTime? modified = null)
	{
		string path = this[relative];
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, text);
		File.SetLastWriteTimeUtc(path, modified ?? Time);
		return path;
	}

	public string MakeDirectory(string relative) => Directory.CreateDirectory(this[relative]).FullName;

	public string Read(string relative) => File.ReadAllText(this[relative]);

	/// <summary>Všechny soubory a složky pod danou složkou, relativně a s lomítky.</summary>
	public string[] Tree(string relative) =>
		[.. Directory.EnumerateFileSystemEntries(this[relative], "*", SearchOption.AllDirectories)
			.Select(p => Path.GetRelativePath(this[relative], p).Replace('\\', '/'))
			.Order(StringComparer.Ordinal)];

	/// <summary>Odkaz na složku. Na Windows junction, protože symbolický odkaz vyžaduje zvláštní oprávnění.</summary>
	public void Link(string relative, string targetRelative)
	{
		string link = this[relative];
		if (OperatingSystem.IsWindows())
		{
			using Process process = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{link}\" \"{this[targetRelative]}\"")
			{
				CreateNoWindow = true,
				RedirectStandardOutput = true
			})!;
			process.WaitForExit();
		}
		else
		{
			Directory.CreateSymbolicLink(link, this[targetRelative]);
		}
		Assert.True(Directory.Exists(link));
		_links.Add(link);
	}

	public Location At(string relative, IFileSystem? fs = null) => new(fs ?? LocalFileSystem.Instance, this[relative]);

	public async Task<FileEntry> Entry(string relative, IFileSystem? fs = null) =>
		await (fs ?? LocalFileSystem.Instance).FindAsync(this[relative]) ?? throw new FileNotFoundException(relative);

	public void Dispose()
	{
		foreach (string link in _links.Where(Directory.Exists))
		{
			Directory.Delete(link, recursive: false);
		}
		Directory.Delete(Root, recursive: true);
	}
}

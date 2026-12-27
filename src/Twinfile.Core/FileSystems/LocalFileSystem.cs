using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Twinfile.Core.Localization;

namespace Twinfile.Core.FileSystems;

public sealed class LocalFileSystem : IFileSystem, IAsyncDisposable
{
	public static readonly LocalFileSystem Instance = new LocalFileSystem();

	private static readonly EnumerationOptions ListOptions = new EnumerationOptions
	{
		AttributesToSkip = FileAttributes.None,
		IgnoreInaccessible = false,
		BufferSize = 65536
	};

	public string Id => "local";

	public string DisplayName => L.T("Tento počítač");

	public bool CanWrite => true;

	public bool PreservesTimestamps => true;

	public bool ReadsInParallel => true;

	public StringComparer NameComparer
	{
		get
		{
			if (!OperatingSystem.IsLinux())
			{
				return StringComparer.OrdinalIgnoreCase;
			}
			return StringComparer.Ordinal;
		}
	}

	public string Root
	{
		get
		{
			if (!OperatingSystem.IsWindows())
			{
				return "/";
			}
			return Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
		}
	}

	/// <summary>Pevný disk v tomhle počítači, ne síť ani vyjímatelný disk.</summary>
	public static bool IsOnFixedDisk(string path)
	{
		return !path.StartsWith("\\\\", StringComparison.Ordinal) && Path.GetPathRoot(path) is { Length: > 0 } root && new DriveInfo(root).DriveType == DriveType.Fixed;
	}

	public string Combine(string directory, string name)
	{
		return Path.Combine(directory, name);
	}

	public string? GetParent(string path)
	{
		return Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path));
	}

	public Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		return Task.Run((Func<IReadOnlyList<FileEntry>>)(() =>
		{
			FileSystemEnumerable<FileEntry> fileSystemEnumerable = new FileSystemEnumerable<FileEntry>(path, Transform, ListOptions);
			List<FileEntry> list = new List<FileEntry>();
			foreach (FileEntry item in fileSystemEnumerable)
			{
				ct.ThrowIfCancellationRequested();
				list.Add(item);
			}
			return list;
		}), ct);
	}

	private static FileEntry Transform(ref FileSystemEntry e)
	{
		return new FileEntry(e.FileName.ToString(), e.ToFullPath(), e.IsDirectory, e.IsDirectory ? 0 : e.Length, e.LastWriteTimeUtc.UtcDateTime, e.IsHidden, (e.Attributes & FileAttributes.ReparsePoint) != 0);
	}

	public Task<FileEntry?> FindAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		return Task.Run(() =>
		{
			FileSystemInfo fileSystemInfo = new FileInfo(path);
			if (!fileSystemInfo.Exists)
			{
				fileSystemInfo = new DirectoryInfo(path);
				if (!fileSystemInfo.Exists)
				{
					return (FileEntry?)null;
				}
			}
			bool isDirectory = fileSystemInfo is DirectoryInfo;
			return new FileEntry(fileSystemInfo.Name, fileSystemInfo.FullName, isDirectory, isDirectory ? 0 : ((FileInfo)fileSystemInfo).Length, fileSystemInfo.LastWriteTimeUtc, (fileSystemInfo.Attributes & FileAttributes.Hidden) != 0, (fileSystemInfo.Attributes & FileAttributes.ReparsePoint) != 0);
		}, ct);
	}

	public Task<Stream> OpenReadAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		return Task.Run((Func<Stream>)(() => new FileStream(path, new FileStreamOptions
		{
			Mode = FileMode.Open,
			Access = FileAccess.Read,
			Share = (FileShare.ReadWrite | FileShare.Delete),
			Options = (FileOptions.Asynchronous | FileOptions.SequentialScan),
			BufferSize = 0
		})), ct);
	}

	/// <summary>Zkopíruje soubor na disku přímo ve Windows.</summary>
	/// <param name="replace">Přepsat existující soubor; do dokončení kopie zůstane ten původní.</param>
	internal static Task CopyFileAsync(string source, string target, bool replace, Action<long>? onProgress, CancellationToken ct)
	{
		return Task.Run(() =>
		{
			if (!replace)
			{
				NativeCopy.Copy(source, target, onProgress, ct);
				return;
			}
			string temp = target + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".twtmp";
			NativeCopy.Copy(source, temp, onProgress, ct);
			try
			{
				File.Move(temp, target, overwrite: true);
			}
			catch
			{
				File.SetAttributes(temp, FileAttributes.Normal);
				File.Delete(temp);
				throw;
			}
		}, ct);
	}

	public Task WriteAsync(string path, Stream content, DateTime? modifiedUtc, CancellationToken ct = default(CancellationToken))
	{
		return WriteAsync(path, content, modifiedUtc, overwrite: true, ct);
	}

	/// <summary>Jako <see cref="WriteAsync(string, Stream, DateTime?, CancellationToken)"/>, ale existující soubor nepřepíše.</summary>
	internal Task WriteNewAsync(string path, Stream content, DateTime? modifiedUtc, CancellationToken ct)
	{
		return WriteAsync(path, content, modifiedUtc, overwrite: false, ct);
	}

	private static async Task WriteAsync(string path, Stream content, DateTime? modifiedUtc, bool overwrite, CancellationToken ct)
	{
		// Nový soubor nemá co poškodit, takže se zapíše rovnou; přejmenování by u mnoha malých souborů zdržovalo.
		string temp = overwrite ? path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".twtmp" : path;
		bool created = false;
		try
		{
			FileStreamOptions options = new FileStreamOptions
			{
				Mode = FileMode.CreateNew,
				Access = FileAccess.Write,
				Share = FileShare.None,
				Options = FileOptions.Asynchronous,
				BufferSize = 0
			};
			await using (FileStream target = new FileStream(temp, options))
			{
				created = true;
				await content.CopyToAsync(target, 1048576, ct);
				if (modifiedUtc is { } modified)
				{
					File.SetLastWriteTimeUtc(target.SafeFileHandle, modified);
				}
			}
			if (overwrite)
			{
				File.Move(temp, path, overwrite: true);
			}
		}
		catch when (created)
		{
			try
			{
				File.Delete(temp);
			}
			catch (IOException)
			{
			}
			catch (UnauthorizedAccessException)
			{
			}
			throw;
		}
	}

	/// <summary>
	/// Soubor rozbalený z archivu staženého z internetu dostane stejnou značku jako archiv, aby před ním Windows
	/// varovaly dál. Rozbalením by se jinak varování ztratilo.
	/// </summary>
	public static void CopyDownloadMark(IFileSystem from, string target, DateTime? modifiedUtc)
	{
		const string stream = ":Zone.Identifier";
		if (!OperatingSystem.IsWindows() || from.ArchivePath is not { } archive || !File.Exists(archive + stream))
		{
			return;
		}
		byte[] mark = File.ReadAllBytes(archive + stream);
		try
		{
			File.WriteAllBytes(target + stream, mark);
		}
		catch (IOException) when (!SupportsMarks(target))
		{
			// Například FAT na flash disku značky neumí.
			return;
		}
		if (modifiedUtc is { } modified)
		{
			File.SetLastWriteTimeUtc(target, modified);
		}
	}

	private static bool SupportsMarks(string path)
	{
		try
		{
			return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).DriveFormat is "NTFS" or "ReFS";
		}
		catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
		{
			return false;
		}
	}

	public Task CreateDirectoryAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		return Task.Run(() =>
		{
			Directory.CreateDirectory(path);
		}, ct);
	}

	public Task DeleteAsync(FileEntry entry, CancellationToken ct = default(CancellationToken))
	{
		return Task.Run(() =>
		{
			if (!entry.IsDirectory)
			{
				File.Delete(entry.Path);
			}
			else
			{
				if (!entry.IsLink && OperatingSystem.IsWindows())
				{
					DeleteLinksInside(entry.Path);
				}
				Directory.Delete(entry.Path, !entry.IsLink);
			}
		}, ct);
	}

	/// <summary>
	/// Rekurzivní Directory.Delete na Windows skončí u junction chybou „Access denied“, i když ji smaže.
	/// Odkazy na složky se proto odstraní předem; jejich cíl zůstane netknutý.
	/// </summary>
	private static void DeleteLinksInside(string directory)
	{
		FileSystemEnumerable<string> links = new FileSystemEnumerable<string>(directory, (ref FileSystemEntry e) => e.ToFullPath(), new EnumerationOptions
		{
			AttributesToSkip = FileAttributes.None,
			IgnoreInaccessible = true,
			RecurseSubdirectories = true
		})
		{
			ShouldIncludePredicate = (ref FileSystemEntry e) => e.IsDirectory && (e.Attributes & FileAttributes.ReparsePoint) != 0,
			ShouldRecursePredicate = (ref FileSystemEntry e) => (e.Attributes & FileAttributes.ReparsePoint) == 0
		};
		foreach (string path in links.ToList())
		{
			// Bez cíle jde o jiný druh složky (OneDrive, připojený svazek), s tou si poradí Directory.Delete.
			if (new DirectoryInfo(path).LinkTarget != null)
			{
				Directory.Delete(path, recursive: false);
			}
		}
	}

	public Task<string> ResolveDirectoryAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		return Task.Run(() => Resolve(Path.GetFullPath(path), 0), ct);
	}

	private static string Resolve(string path, int depth)
	{
		string? parent = Path.GetDirectoryName(path);
		if (parent == null || depth > 100)
		{
			return path;
		}
		string current = Path.Combine(Resolve(parent, depth + 1), Path.GetFileName(path));
		try
		{
			string? target = new DirectoryInfo(current).ResolveLinkTarget(returnFinalTarget: true)?.FullName;
			return target == null ? current : Resolve(Path.TrimEndingDirectorySeparator(target), depth + 1);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			return current;
		}
	}

	public Task RenameAsync(FileEntry entry, string newPath, CancellationToken ct = default(CancellationToken))
	{
		return Task.Run(() =>
		{
			if (entry.IsDirectory)
			{
				Directory.Move(entry.Path, newPath);
			}
			else
			{
				File.Move(entry.Path, newPath);
			}
		}, ct);
	}

	public ValueTask DisposeAsync()
	{
		return ValueTask.CompletedTask;
	}
}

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
			bool flag = fileSystemInfo is DirectoryInfo;
			return new FileEntry(fileSystemInfo.Name, fileSystemInfo.FullName, flag, flag ? 0 : ((FileInfo)fileSystemInfo).Length, fileSystemInfo.LastWriteTimeUtc, (fileSystemInfo.Attributes & FileAttributes.Hidden) != 0, (fileSystemInfo.Attributes & FileAttributes.ReparsePoint) != 0);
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

	public async Task WriteAsync(string path, Stream content, DateTime? modifiedUtc, CancellationToken ct = default(CancellationToken))
	{
		string temp = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".twtmp";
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
				await content.CopyToAsync(target, 1048576, ct);
			}
			if (modifiedUtc.HasValue)
			{
				DateTime valueOrDefault = modifiedUtc.GetValueOrDefault();
				File.SetLastWriteTimeUtc(temp, valueOrDefault);
			}
			File.Move(temp, path, overwrite: true);
		}
		catch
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

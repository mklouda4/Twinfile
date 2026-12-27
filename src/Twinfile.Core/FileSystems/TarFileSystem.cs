using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using Twinfile.Core.Localization;

namespace Twinfile.Core.FileSystems;

public sealed class TarFileSystem(string archivePath) : IFileSystem, IAsyncDisposable
{
	private VirtualTree? _tree;

	public string Id => "tar:" + archivePath;

	public string ArchivePath => archivePath;

	public string DisplayName => Path.GetFileName(archivePath);

	public bool CanWrite => false;

	public bool PreservesTimestamps => true;

	public StringComparer NameComparer => StringComparer.Ordinal;

	public string Root => "/";

	public string Combine(string directory, string name)
	{
		return UnixPath.Combine(directory, name);
	}

	public string? GetParent(string path)
	{
		return UnixPath.GetParent(path);
	}

	private Stream OpenArchive()
	{
		FileStream fileStream = File.OpenRead(archivePath);
		if (!archivePath.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) && !archivePath.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase))
		{
			return fileStream;
		}
		return new GZipStream(fileStream, CompressionMode.Decompress);
	}

	private static bool IsFile(TarEntry e)
	{
		TarEntryType entryType = e.EntryType;
		if (entryType == TarEntryType.V7RegularFile || entryType == TarEntryType.RegularFile || entryType == TarEntryType.ContiguousFile)
		{
			return true;
		}
		return false;
	}

	private async Task<VirtualTree> TreeAsync(CancellationToken ct)
	{
		if (_tree != null)
		{
			return _tree;
		}
		VirtualTree tree = new VirtualTree();
		VirtualTree result;
		await using (Stream stream = OpenArchive())
		{
			VirtualTree virtualTree;
			await using (TarReader reader = new TarReader(stream))
			{
				while (true)
				{
					TarEntry? tarEntry = await reader.GetNextEntryAsync(copyData: false, ct);
					if (tarEntry == null)
					{
						break;
					}
					if (IsFile(tarEntry) || tarEntry.EntryType == TarEntryType.Directory)
					{
						tree.Add(tarEntry.Name, !IsFile(tarEntry), tarEntry.Length, tarEntry.ModificationTime.UtcDateTime);
					}
				}
				virtualTree = (_tree = tree);
			}
			result = virtualTree;
		}
		return result;
	}

	public async Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		return (await TreeAsync(ct)).List(path);
	}

	public async Task<FileEntry?> FindAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		return (await TreeAsync(ct)).Find(path);
	}

	public async Task<Stream> OpenReadAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		string key = (await TreeAsync(ct)).GetKey(path);
		Stream archiveStream = OpenArchive();
		TarReader reader = new TarReader(archiveStream);
		try
		{
			while (true)
			{
				TarEntry? tarEntry = await reader.GetNextEntryAsync(copyData: false, ct);
				if (tarEntry == null)
				{
					break;
				}
				if (IsFile(tarEntry) && tarEntry.Name == key)
				{
					return new OwningStream(tarEntry.DataStream ?? Stream.Null, reader);
				}
			}
			throw new FileNotFoundException(path);
		}
		catch
		{
			await reader.DisposeAsync();
			throw;
		}
	}

	private static NotSupportedException ReadOnly()
	{
		return new NotSupportedException(L.T("Archivy TAR jsou jen pro čtení."));
	}

	public Task WriteAsync(string path, Stream content, DateTime? modifiedUtc, CancellationToken ct = default(CancellationToken))
	{
		throw ReadOnly();
	}

	public Task CreateDirectoryAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		throw ReadOnly();
	}

	public Task DeleteAsync(FileEntry entry, CancellationToken ct = default(CancellationToken))
	{
		throw ReadOnly();
	}

	public Task RenameAsync(FileEntry entry, string newPath, CancellationToken ct = default(CancellationToken))
	{
		throw ReadOnly();
	}

	public ValueTask DisposeAsync()
	{
		return ValueTask.CompletedTask;
	}
}

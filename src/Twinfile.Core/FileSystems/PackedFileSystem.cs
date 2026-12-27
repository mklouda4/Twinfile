using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Readers;
using Twinfile.Core.Localization;

namespace Twinfile.Core.FileSystems;

public sealed class PackedFileSystem(string archivePath) : IFileSystem, IAsyncDisposable
{
	private VirtualTree? _tree;

	public string Id => "packed:" + archivePath;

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

	private IArchive Open()
	{
		return ArchiveFactory.OpenArchive(archivePath, ReaderOptions.ForFilePath);
	}

	private async Task<VirtualTree> TreeAsync(CancellationToken ct)
	{
		VirtualTree? virtualTree = _tree;
		if (virtualTree == null)
		{
			virtualTree = (_tree = await Task.Run(() =>
			{
				using IArchive archive = Open();
				VirtualTree virtualTree2 = new VirtualTree();
				foreach (IArchiveEntry entry in archive.Entries)
				{
					if (entry.Key != null && entry.LinkTarget == null)
					{
						virtualTree2.Add(entry.Key, entry.IsDirectory, entry.Size, entry.LastModifiedTime?.ToUniversalTime() ?? DateTime.UnixEpoch);
					}
				}
				return virtualTree2;
			}, ct));
		}
		return virtualTree;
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
		return await Task.Run((Func<Stream>)(() =>
		{
			IArchive archive = Open();
			try
			{
				return new OwningStream(archive.Entries.First((IArchiveEntry e) => e.Key == key).OpenEntryStream(), archive);
			}
			catch
			{
				archive.Dispose();
				throw;
			}
		}), ct);
	}

	private static NotSupportedException ReadOnly()
	{
		return new NotSupportedException(L.T("Archivy 7z a RAR jsou jen pro čtení."));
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

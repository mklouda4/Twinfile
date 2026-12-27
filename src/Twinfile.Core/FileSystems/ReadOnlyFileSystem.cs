using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Twinfile.Core.Localization;

namespace Twinfile.Core.FileSystems;

public sealed class ReadOnlyFileSystem(IFileSystem inner) : IFileSystem, IAsyncDisposable
{
	public string Id => inner.Id;

	public string StorageId => inner.StorageId;

	public string DisplayName => inner.DisplayName;

	public bool CanWrite => false;

	public bool PreservesTimestamps => inner.PreservesTimestamps;

	public StringComparer NameComparer => inner.NameComparer;

	public string Root => inner.Root;

	public string? ArchivePath => inner.ArchivePath;

	public string Combine(string directory, string name)
	{
		return inner.Combine(directory, name);
	}

	public string? GetParent(string path)
	{
		return inner.GetParent(path);
	}

	public Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		return inner.ListAsync(path, ct);
	}

	public Task<FileEntry?> FindAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		return inner.FindAsync(path, ct);
	}

	public Task<Stream> OpenReadAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		return inner.OpenReadAsync(path, ct);
	}

	private static NotSupportedException Denied()
	{
		return new NotSupportedException(L.T("Vnořený archiv je jen pro čtení."));
	}

	public Task WriteAsync(string path, Stream content, DateTime? modifiedUtc, CancellationToken ct = default(CancellationToken))
	{
		throw Denied();
	}

	public Task CreateDirectoryAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		throw Denied();
	}

	public Task DeleteAsync(FileEntry entry, CancellationToken ct = default(CancellationToken))
	{
		throw Denied();
	}

	public Task RenameAsync(FileEntry entry, string newPath, CancellationToken ct = default(CancellationToken))
	{
		throw Denied();
	}

	public ValueTask DisposeAsync()
	{
		return inner.DisposeAsync();
	}
}

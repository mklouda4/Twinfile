using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Twinfile.Core.FileSystems;

public interface IFileSystem : IAsyncDisposable
{
	string Id { get; }

	string DisplayName { get; }

	bool CanWrite { get; }

	bool PreservesTimestamps { get; }

	StringComparer NameComparer { get; }

	string Root { get; }

	string Combine(string directory, string name);

	string? GetParent(string path);

	Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken ct = default(CancellationToken));

	Task<FileEntry?> FindAsync(string path, CancellationToken ct = default(CancellationToken));

	Task<Stream> OpenReadAsync(string path, CancellationToken ct = default(CancellationToken));

	Task WriteAsync(string path, Stream content, DateTime? modifiedUtc, CancellationToken ct = default(CancellationToken));

	Task CreateDirectoryAsync(string path, CancellationToken ct = default(CancellationToken));

	Task DeleteAsync(FileEntry entry, CancellationToken ct = default(CancellationToken));

	Task RenameAsync(FileEntry entry, string newPath, CancellationToken ct = default(CancellationToken));

	/// <summary>Skutečná cesta ke složce bez odkazů po cestě. Slouží k poznání, že dvě cesty vedou na totéž místo.</summary>
	Task<string> ResolveDirectoryAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		return Task.FromResult(path);
	}

	Task<IWriteBatch> BeginBatchAsync(CancellationToken ct = default(CancellationToken))
	{
		return Task.FromResult((IWriteBatch)NoBatch.Instance);
	}
}

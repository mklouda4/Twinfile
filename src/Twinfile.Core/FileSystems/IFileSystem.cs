using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Twinfile.Core.FileSystems;

public interface IFileSystem : IAsyncDisposable
{
	string Id { get; }

	/// <summary>Stejné u dvou spojení na totéž úložiště, i když je adresa pokaždé napsaná jinak velkými písmeny.</summary>
	string StorageId => Id;

	string DisplayName { get; }

	bool CanWrite { get; }

	bool PreservesTimestamps { get; }

	StringComparer NameComparer { get; }

	string Root { get; }

	/// <summary>Soubor na místním disku, ze kterého obsah pochází, pokud jde o archiv.</summary>
	string? ArchivePath => null;

	string Combine(string directory, string name);

	string? GetParent(string path);

	Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken ct = default(CancellationToken));

	Task<FileEntry?> FindAsync(string path, CancellationToken ct = default(CancellationToken));

	Task<Stream> OpenReadAsync(string path, CancellationToken ct = default(CancellationToken));

	Task WriteAsync(string path, Stream content, DateTime? modifiedUtc, CancellationToken ct = default(CancellationToken));

	/// <summary>Uloží nový obsah existujícího souboru po úpravě v editoru. Práva a vlastník mají zůstat.</summary>
	Task OverwriteAsync(string path, Stream content, CancellationToken ct = default(CancellationToken))
	{
		return WriteAsync(path, content, null, ct);
	}

	Task CreateDirectoryAsync(string path, CancellationToken ct = default(CancellationToken));

	Task DeleteAsync(FileEntry entry, CancellationToken ct = default(CancellationToken));

	Task RenameAsync(FileEntry entry, string newPath, CancellationToken ct = default(CancellationToken));

	/// <summary>Skutečná cesta ke složce bez odkazů po cestě. Slouží k poznání, že dvě cesty vedou na totéž místo.</summary>
	Task<string> ResolveDirectoryAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		return Task.FromResult(path);
	}

	/// <summary>Jde číst víc souborů najednou a zrychlí se tím?</summary>
	bool ReadsInParallel => false;

	/// <summary>Oznámí čtení mnoha souborů. Archiv může do uvolnění zůstat otevřený, místo aby se otevíral pro každý zvlášť.</summary>
	IDisposable? BeginRead()
	{
		return null;
	}

	Task<IWriteBatch> BeginBatchAsync(CancellationToken ct = default(CancellationToken))
	{
		return Task.FromResult((IWriteBatch)NoBatch.Instance);
	}
}

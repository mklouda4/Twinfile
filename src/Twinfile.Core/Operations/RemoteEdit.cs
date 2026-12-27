using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Twinfile.Core.FileSystems;

namespace Twinfile.Core.Operations;

public enum RemoteSave
{
	/// <summary>Obsah se od posledního nahrání nezměnil.</summary>
	Unchanged,
	Saved,
	/// <summary>Soubor na serveru mezitím změnil nebo smazal někdo jiný. Nic se nenahrálo.</summary>
	Conflict
}

/// <summary>Soubor ze serveru otevřený v programu na tomto počítači. Po každém uložení se nahraje zpět.</summary>
public sealed class RemoteEdit
{
	private (DateTime, long)? _uploaded;

	private (DateTime, long)? _skipped;

	private (DateTime, long)? _lastSeen;

	/// <summary>Stav souboru na serveru po posledním nahrání. Null, když se ho nepodařilo zjistit.</summary>
	private (DateTime, long)? _remote;

	private byte[] _hash;

	private bool _uploadFailed;

	public IFileSystem FileSystem { get; }

	public FileEntry Entry { get; }

	public string LocalPath { get; }

	private RemoteEdit(IFileSystem fs, FileEntry entry, string localPath, byte[] hash)
	{
		FileSystem = fs;
		Entry = entry;
		LocalPath = localPath;
		_hash = hash;
		_uploaded = LocalStamp();
		_remote = Stamp(entry);
	}

	/// <param name="download">Stáhne soubor na disk a vrátí cestu k němu.</param>
	public static async Task<RemoteEdit> StartAsync(IFileSystem fs, string path, Func<FileEntry, CancellationToken, Task<string>> download, CancellationToken ct = default)
	{
		// Výpis v panelu může být starý, stav na serveru se proto zjistí znovu těsně před stažením.
		FileEntry entry = await fs.FindAsync(path, ct) ?? throw new FileNotFoundException(path);
		string localPath = await download(entry, ct);
		return new RemoteEdit(fs, entry, localPath, SHA256.HashData(await ReadAsync(localPath, ct)));
	}

	/// <summary>Uložené změny, které na serveru ještě nejsou.</summary>
	public bool HasUnsaved => LocalStamp() is { } stamp && stamp != _uploaded;

	/// <summary>
	/// Volá se pravidelně. Vrátí true, až když se soubor od minulého volání nezměnil, aby se nenahrál rozepsaný.
	/// </summary>
	public bool IsReadyToSave()
	{
		(DateTime, long)? stamp = LocalStamp();
		bool settled = stamp != null && stamp == _lastSeen;
		_lastSeen = stamp;
		return settled && stamp != _uploaded && stamp != _skipped;
	}

	/// <summary>Tuhle uloženou verzi už nenabízet; další uložení v editoru se nahraje zase.</summary>
	public void Skip()
	{
		_skipped = LocalStamp();
	}

	public async Task<bool> IsRemoteUnchangedAsync(CancellationToken ct = default)
	{
		FileEntry? current = await FileSystem.FindAsync(Entry.Path, ct);
		if (current == null)
		{
			return false;
		}
		if (_remote != null)
		{
			return Stamp(current) == _remote;
		}
		await using Stream content = await FileSystem.OpenReadAsync(Entry.Path, ct);
		return (await SHA256.HashDataAsync(content, ct)).SequenceEqual(_hash);
	}

	public async Task<RemoteSave> SaveAsync(bool overwrite, CancellationToken ct = default)
	{
		(DateTime, long)? stamp = LocalStamp();
		byte[] content = await ReadAsync(LocalPath, ct);
		byte[] hash = SHA256.HashData(content);
		if (!_uploadFailed && hash.SequenceEqual(_hash))
		{
			_uploaded = stamp;
			return RemoteSave.Unchanged;
		}
		// Po nepovedeném nahrání může být soubor na serveru neúplný, a to není cizí změna.
		if (!overwrite && !_uploadFailed && !await IsRemoteUnchangedAsync(ct))
		{
			return RemoteSave.Conflict;
		}
		_uploadFailed = true;
		using (MemoryStream stream = new MemoryStream(content, writable: false))
		{
			await FileSystem.OverwriteAsync(Entry.Path, stream, ct);
		}
		_hash = hash;
		_uploaded = stamp;
		_uploadFailed = false;
		_remote = null;
		try
		{
			FileEntry? saved = await FileSystem.FindAsync(Entry.Path, ct);
			_remote = saved == null ? null : Stamp(saved);
		}
		catch (Exception ex) when (CopyEngine.IsExpected(ex, ct))
		{
			// Nahráno je. Příští uložení pozná cizí změnu podle obsahu.
		}
		return RemoteSave.Saved;
	}

	private static async Task<byte[]> ReadAsync(string path, CancellationToken ct)
	{
		await using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
		using MemoryStream content = new MemoryStream();
		await stream.CopyToAsync(content, ct);
		return content.ToArray();
	}

	private static (DateTime, long) Stamp(FileEntry entry) => (entry.ModifiedUtc, entry.Size);

	/// <summary>Null, když soubor zrovna není; některé editory ho při ukládání na chvíli smažou.</summary>
	private (DateTime, long)? LocalStamp()
	{
		FileInfo file = new FileInfo(LocalPath);
		return file.Exists ? (file.LastWriteTimeUtc, file.Length) : null;
	}
}

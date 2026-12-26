using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Twinfile.Core.Localization;

namespace Twinfile.Core.FileSystems;

public sealed class ZipFileSystem(string archivePath) : IFileSystem, IAsyncDisposable
{
	private sealed class Batch(ZipFileSystem owner, string temp, ZipArchive archive) : IWriteBatch, IAsyncDisposable
	{
		private bool _done;

		public ZipArchive Archive => archive;

		public async Task CommitAsync(CancellationToken ct = default(CancellationToken))
		{
			await Task.Run(() =>
			{
				archive.Dispose();
				File.Move(temp, owner.ArchivePath, overwrite: true);
			}, CancellationToken.None);
			Finish();
		}

		public ValueTask DisposeAsync()
		{
			if (_done)
			{
				return ValueTask.CompletedTask;
			}
			try
			{
				archive.Dispose();
			}
			catch (Exception ex) when ((ex is IOException || ex is InvalidDataException || ex is ObjectDisposedException) ? true : false)
			{
			}
			try
			{
				File.Delete(temp);
			}
			catch (IOException)
			{
			}
			Finish();
			return ValueTask.CompletedTask;
		}

		private void Finish()
		{
			_done = true;
			owner._batch = null;
			owner._tree = null;
			owner._gate.Release();
		}
	}

	private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

	private VirtualTree? _tree;

	private (DateTime, long) _stamp;

	private Batch? _batch;

	private readonly Lock _readersLock = new Lock();

	private readonly Stack<(ZipArchive Zip, (DateTime, long) Stamp)> _readers = new Stack<(ZipArchive, (DateTime, long))>();

	private int _reading;

	public string ArchivePath => archivePath;

	public string Id => "zip:" + archivePath;

	public string DisplayName => Path.GetFileName(archivePath);

	public bool CanWrite => true;

	public bool PreservesTimestamps => true;

	public bool ReadsInParallel => true;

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

	private async Task<VirtualTree> TreeAsync(CancellationToken ct)
	{
		if (_batch != null)
		{
			VirtualTree tree = _tree;
			if (tree != null)
			{
				return tree;
			}
		}
		await _gate.WaitAsync(ct);
		try
		{
			FileInfo fileInfo = new FileInfo(archivePath);
			(DateTime, long) tuple = (fileInfo.LastWriteTimeUtc, fileInfo.Exists ? fileInfo.Length : (-1));
			if (_tree != null)
			{
				(DateTime, long) tuple2 = tuple;
				(DateTime, long) stamp = _stamp;
				if (tuple2.Item1 == stamp.Item1 && tuple2.Item2 == stamp.Item2)
				{
					return _tree;
				}
			}
			_stamp = tuple;
			return _tree = await Task.Run(() =>
			{
				using ZipArchive zip = ZipFile.OpenRead(archivePath);
				return BuildTree(zip);
			}, ct);
		}
		finally
		{
			_gate.Release();
		}
	}

	private static VirtualTree BuildTree(ZipArchive zip)
	{
		VirtualTree virtualTree = new VirtualTree();
		foreach (ZipArchiveEntry entry in zip.Entries)
		{
			bool isDirectory = entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');
			long size = ((zip.Mode == ZipArchiveMode.Read) ? entry.Length : 0);
			virtualTree.Add(entry.FullName, isDirectory, size, entry.LastWriteTime.UtcDateTime);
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
		Lease lease = await Task.Run(Rent, ct);
		try
		{
			return new OwningStream((lease.Zip.GetEntry(key) ?? throw new FileNotFoundException(path)).Open(), lease);
		}
		catch
		{
			lease.Dispose();
			throw;
		}
	}

	/// <summary>
	/// Otevření znamená načíst seznam všech souborů, takže při rozbalování by čas rostl s druhou mocninou jejich počtu.
	/// Mimo hromadné čtení se archiv hned zavírá, aby ho mohl kdokoli přepsat nebo smazat.
	/// </summary>
	public IDisposable BeginRead()
	{
		lock (_readersLock)
		{
			_reading++;
		}
		return new ReadSession(this);
	}

	private (DateTime, long) CurrentStamp()
	{
		FileInfo file = new FileInfo(archivePath);
		return (file.LastWriteTimeUtc, file.Exists ? file.Length : -1);
	}

	private Lease Rent()
	{
		(DateTime, long) stamp = CurrentStamp();
		lock (_readersLock)
		{
			while (_readers.TryPop(out var reader))
			{
				if (reader.Stamp == stamp)
				{
					return new Lease(this, reader.Zip, stamp);
				}
				reader.Zip.Dispose();
			}
		}
		return new Lease(this, ZipFile.OpenRead(archivePath), stamp);
	}

	private sealed class Lease(ZipFileSystem owner, ZipArchive zip, (DateTime, long) stamp) : IDisposable
	{
		private int _disposed;

		public ZipArchive Zip => zip;

		public void Dispose()
		{
			if (Interlocked.Exchange(ref _disposed, 1) != 0)
			{
				return;
			}
			lock (owner._readersLock)
			{
				if (owner._reading > 0)
				{
					owner._readers.Push((zip, stamp));
					return;
				}
			}
			zip.Dispose();
		}
	}

	private sealed class ReadSession(ZipFileSystem owner) : IDisposable
	{
		private int _disposed;

		public void Dispose()
		{
			if (Interlocked.Exchange(ref _disposed, 1) != 0)
			{
				return;
			}
			lock (owner._readersLock)
			{
				if (--owner._reading > 0)
				{
					return;
				}
				while (owner._readers.TryPop(out var reader))
				{
					reader.Zip.Dispose();
				}
			}
		}
	}

	public Task WriteAsync(string path, Stream content, DateTime? modifiedUtc, CancellationToken ct = default(CancellationToken))
	{
		return EditAsync(async (ZipArchive zip) =>
		{
			string entryName = path.TrimStart('/');
			zip.GetEntry(entryName)?.Delete();
			FileEntry fileEntry = _tree?.Find(path);
			if ((object)fileEntry != null && !fileEntry.IsDirectory)
			{
				zip.GetEntry(_tree.GetKey(path))?.Delete();
			}
			ZipArchiveEntry entry = zip.CreateEntry(entryName);
			if (modifiedUtc.HasValue)
			{
				DateTime valueOrDefault = modifiedUtc.GetValueOrDefault();
				int year = valueOrDefault.Year;
				if (year >= 1980 && year <= 2107)
				{
					entry.LastWriteTime = new DateTimeOffset(valueOrDefault, TimeSpan.Zero).ToLocalTime();
				}
			}
			try
			{
				await using Stream target = entry.Open();
				await content.CopyToAsync(target, 1048576, ct);
			}
			catch
			{
				entry.Delete();
				throw;
			}
		}, ct);
	}

	public Task CreateDirectoryAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		return EditAsync((ZipArchive zip) =>
		{
			if ((object)BuildTree(zip).Find(path) == null)
			{
				zip.CreateEntry(path.Trim('/') + "/");
			}
			return Task.CompletedTask;
		}, ct);
	}

	public Task DeleteAsync(FileEntry entry, CancellationToken ct = default(CancellationToken))
	{
		return EditAsync((ZipArchive zip) =>
		{
			foreach (ZipArchiveEntry item in Matching(zip, entry))
			{
				item.Delete();
			}
			return Task.CompletedTask;
		}, ct);
	}

	public Task RenameAsync(FileEntry entry, string newPath, CancellationToken ct = default(CancellationToken))
	{
		return EditAsync(async (ZipArchive zip) =>
		{
			if ((object)BuildTree(zip).Find(newPath) != null)
			{
				throw new IOException(L.F($"{newPath} už existuje."));
			}
			string oldPrefix = entry.Path.Trim('/');
			foreach (ZipArchiveEntry e in Matching(zip, entry))
			{
				string text = Normalize(e.FullName);
				int length = oldPrefix.Length;
				string text2 = text.Substring(length, text.Length - length);
				bool flag = e.FullName.EndsWith('/') || e.FullName.EndsWith('\\');
				ZipArchiveEntry zipArchiveEntry = zip.CreateEntry(newPath.Trim('/') + text2 + (flag ? "/" : ""));
				zipArchiveEntry.LastWriteTime = e.LastWriteTime;
				if (!flag)
				{
					await using Stream source = e.Open();
					await using Stream target = zipArchiveEntry.Open();
					await source.CopyToAsync(target, ct);
				}
				e.Delete();
			}
		}, ct);
	}

	private static string Normalize(string key)
	{
		return string.Join('/', from p in key.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)
			where p != "."
			select p);
	}

	private static List<ZipArchiveEntry> Matching(ZipArchive zip, FileEntry entry)
	{
		string path = entry.Path.Trim('/');
		return zip.Entries.Where((ZipArchiveEntry e) =>
		{
			string text = Normalize(e.FullName);
			return text == path || (entry.IsDirectory && text.StartsWith(path + "/", StringComparison.Ordinal));
		}).ToList();
	}

	private async Task EditAsync(Func<ZipArchive, Task> edit, CancellationToken ct)
	{
		Batch batch = _batch;
		if (batch != null)
		{
			await edit(batch.Archive);
			return;
		}
		await using IWriteBatch batch2 = await BeginBatchAsync(ct);
		await edit(((Batch)batch2).Archive);
		await batch2.CommitAsync(ct);
	}

	public async Task<IWriteBatch> BeginBatchAsync(CancellationToken ct = default(CancellationToken))
	{
		await TreeAsync(ct);
		await _gate.WaitAsync(ct);
		string temp = archivePath + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".twtmp";
		try
		{
			await Task.Run(() =>
			{
				File.Copy(archivePath, temp);
			}, ct);
			return _batch = new Batch(this, temp, ZipFile.Open(temp, ZipArchiveMode.Update));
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
			_gate.Release();
			throw;
		}
	}

	public static void CreateEmpty(string path)
	{
		using FileStream stream = new FileStream(path, FileMode.CreateNew);
		using (new ZipArchive(stream, ZipArchiveMode.Create))
		{
		}
	}

	public ValueTask DisposeAsync()
	{
		return ValueTask.CompletedTask;
	}
}

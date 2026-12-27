using Twinfile.Core.FileSystems;

namespace Twinfile.Core.Tests;

/// <summary>
/// Zastupuje vzdálené úložiště: data leží na disku, ale jádro ho nepozná jako <see cref="LocalFileSystem"/>.
/// Přes háčky jde vyvolat chybu nebo změnu uprostřed operace.
/// </summary>
internal sealed class RemoteFileSystem(string id = "remote") : IFileSystem
{
	private static readonly LocalFileSystem Inner = LocalFileSystem.Instance;

	public Func<string, Stream, Stream> OnRead { get; set; } = (_, stream) => stream;

	public Action<string> OnWritten { get; set; } = _ => { };

	public Action OnFind { get; set; } = () => { };

	public Action<string> OnCreateDirectory { get; set; } = _ => { };

	public string Id => id;

	public string DisplayName => id;

	public bool CanWrite => true;

	public bool PreservesTimestamps => true;

	public StringComparer NameComparer => Inner.NameComparer;

	public string Root => Inner.Root;

	public string Combine(string directory, string name) => Inner.Combine(directory, name);

	public string? GetParent(string path) => Inner.GetParent(path);

	public Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken ct = default) => Inner.ListAsync(path, ct);

	public Task<FileEntry?> FindAsync(string path, CancellationToken ct = default)
	{
		OnFind();
		return Inner.FindAsync(path, ct);
	}

	public async Task<Stream> OpenReadAsync(string path, CancellationToken ct = default) => OnRead(path, await Inner.OpenReadAsync(path, ct));

	public async Task WriteAsync(string path, Stream content, DateTime? modifiedUtc, CancellationToken ct = default)
	{
		await Inner.WriteAsync(path, content, modifiedUtc, ct);
		OnWritten(path);
	}

	public Task CreateDirectoryAsync(string path, CancellationToken ct = default)
	{
		OnCreateDirectory(path);
		return Inner.CreateDirectoryAsync(path, ct);
	}

	public Task DeleteAsync(FileEntry entry, CancellationToken ct = default) => Inner.DeleteAsync(entry, ct);

	public Task RenameAsync(FileEntry entry, string newPath, CancellationToken ct = default) => Inner.RenameAsync(entry, newPath, ct);

	public Task<string> ResolveDirectoryAsync(string path, CancellationToken ct = default) => Inner.ResolveDirectoryAsync(path, ct);

	public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>Přečte pár bajtů a pak provede zadanou akci, typicky vyhodí výjimku.</summary>
internal sealed class InterruptedStream(Stream inner, Action interrupt) : Stream
{
	private bool _started;

	public override bool CanRead => true;

	public override bool CanSeek => false;

	public override bool CanWrite => false;

	public override long Length => inner.Length;

	public override long Position { get => inner.Position; set => throw new NotSupportedException(); }

	public override int Read(byte[] buffer, int offset, int count)
	{
		if (_started)
		{
			interrupt();
		}
		_started = true;
		return inner.Read(buffer, offset, Math.Min(count, 3));
	}

	public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
	{
		if (_started)
		{
			interrupt();
			ct.ThrowIfCancellationRequested();
		}
		_started = true;
		return inner.ReadAsync(buffer[..Math.Min(buffer.Length, 3)], ct);
	}

	public override void Flush()
	{
	}

	public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

	public override void SetLength(long value) => throw new NotSupportedException();

	public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

	protected override void Dispose(bool disposing)
	{
		if (disposing)
		{
			inner.Dispose();
		}
	}
}

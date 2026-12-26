using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Twinfile.Core.FileSystems;

public sealed class OwningStream(Stream inner, IDisposable owner) : Stream
{
	public override bool CanRead => true;

	public override bool CanSeek => false;

	public override bool CanWrite => false;

	public override long Length => inner.Length;

	public override long Position
	{
		get
		{
			return inner.Position;
		}
		set
		{
			throw new NotSupportedException();
		}
	}

	public override void Flush()
	{
	}

	public override int Read(byte[] buffer, int offset, int count)
	{
		return inner.Read(buffer, offset, count);
	}

	public override int Read(Span<byte> buffer)
	{
		return inner.Read(buffer);
	}

	public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default(CancellationToken))
	{
		return inner.ReadAsync(buffer, ct);
	}

	public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
	{
		return inner.ReadAsync(buffer, offset, count, ct);
	}

	public override long Seek(long offset, SeekOrigin origin)
	{
		throw new NotSupportedException();
	}

	public override void SetLength(long value)
	{
		throw new NotSupportedException();
	}

	public override void Write(byte[] buffer, int offset, int count)
	{
		throw new NotSupportedException();
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing)
		{
			inner.Dispose();
			owner.Dispose();
		}
		base.Dispose(disposing);
	}
}

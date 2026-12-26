using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Twinfile.Core.Operations;

internal sealed class CountingStream(Stream inner, Action<int> onRead) : Stream
{
	public override bool CanRead => true;

	public override bool CanSeek => false;

	public override bool CanWrite => false;

	public override long Length => inner.Length;

	public override long Position
	{
		get
		{
			throw new NotSupportedException();
		}
		set
		{
			throw new NotSupportedException();
		}
	}

	public override int Read(byte[] buffer, int offset, int count)
	{
		int num = inner.Read(buffer, offset, count);
		onRead(num);
		return num;
	}

	public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default(CancellationToken))
	{
		int num = await inner.ReadAsync(buffer, ct);
		onRead(num);
		return num;
	}

	public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
	{
		return ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
	}

	public override void Flush()
	{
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
}

using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Twinfile.Core.Viewing;

public sealed class LargeFile : IDisposable
{
	public const int MaxLineBytes = 4096;

	private const int LineSearchLimit = 1048576;

	private const int BlockSize = 65536;

	private readonly SafeFileHandle _handle;

	private readonly Encoding _encoding1250;

	public string Path { get; }

	public long Length => RandomAccess.GetLength(_handle);

	public TextKind Kind { get; set; }

	public bool LooksBinary { get; private set; }

	private int Unit
	{
		get
		{
			return Kind is TextKind.Utf16Le or TextKind.Utf16Be ? 2 : 1;
		}
	}

	private Encoding Encoding => Kind switch
	{
		TextKind.Windows1250 => _encoding1250, 
		TextKind.Utf16Le => System.Text.Encoding.Unicode, 
		TextKind.Utf16Be => System.Text.Encoding.BigEndianUnicode, 
		_ => System.Text.Encoding.UTF8, 
	};

	public LargeFile(string path)
	{
		System.Text.Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
		_encoding1250 = System.Text.Encoding.GetEncoding(1250);
		_handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.RandomAccess, 0L);
		Path = path;
		Detect();
	}

	public byte[] Read(long offset, int count)
	{
		count = (int)Math.Clamp(Length - offset, 0L, count);
		byte[] data = new byte[count];
		int read;
		for (int done = 0; done < count; done += read)
		{
			read = RandomAccess.Read(_handle, data.AsSpan(done), offset + done);
			if (read == 0)
			{
				return data[..done];
			}
		}
		return data;
	}

	private void Detect()
	{
		byte[] data = Read(0L, BlockSize);
		if (data is [0xFF, 0xFE, ..])
		{
			Kind = TextKind.Utf16Le;
			return;
		}
		if (data is [0xFE, 0xFF, ..])
		{
			Kind = TextKind.Utf16Be;
			return;
		}
		LooksBinary = data.AsSpan().Contains((byte)0);
		Span<byte> rest = data.AsSpan();
		while (!rest.IsEmpty)
		{
			if (Rune.DecodeFromUtf8(rest, out var _, out var bytesConsumed) != OperationStatus.Done)
			{
				if (rest.Length > 3 || data.Length < BlockSize)
				{
					Kind = TextKind.Windows1250;
				}
				break;
			}
			rest = rest[bytesConsumed..];
		}
	}

	private bool IsNewLine(ReadOnlySpan<byte> data, int i)
	{
		return Kind switch
		{
			TextKind.Utf16Le => data[i] == 10 && data[i + 1] == 0, 
			TextKind.Utf16Be => data[i] == 0 && data[i + 1] == 10, 
			_ => data[i] == 10, 
		};
	}

	public IReadOnlyList<ViewLine> ReadLines(long offset, int count)
	{
		List<ViewLine> lines = new List<ViewLine>(count);
		long length = Length;
		byte[] block = Array.Empty<byte>();
		long blockStart = offset;
		while (lines.Count < count && offset < length)
		{
			int position = (int)(offset - blockStart);
			if ((block.Length - position < MaxLineBytes && blockStart + block.Length < length) || block.Length == 0)
			{
				blockStart = offset;
				position = 0;
				block = Read(offset, BlockSize);
				if (block.Length == 0)
				{
					break;
				}
			}
			int lineLength = LineLength(block.AsSpan(position));
			lines.Add(new ViewLine(offset, lineLength, Decode(block.AsSpan(position, lineLength))));
			offset += lineLength;
		}
		return lines;
	}

	private int LineLength(ReadOnlySpan<byte> data)
	{
		int limit = Math.Min(data.Length, MaxLineBytes);
		if (Unit == 1)
		{
			int newLine = data[..limit].IndexOf((byte)10);
			if (newLine >= 0)
			{
				return newLine + 1;
			}
		}
		else
		{
			for (int i = 0; i + 1 < limit; i += 2)
			{
				if (IsNewLine(data, i))
				{
					return i + 2;
				}
			}
		}
		if (limit == data.Length)
		{
			return limit;
		}
		if (Kind == TextKind.Utf8)
		{
			for (int end = limit; end > limit - 4; end--)
			{
				if ((data[end] & 0xC0) != 128)
				{
					return end;
				}
			}
		}
		return limit;
	}

	private string Decode(ReadOnlySpan<byte> line)
	{
		string text = Encoding.GetString(line).TrimEnd(new char[2] { '\n', '\r' });
		return text.StartsWith('\ufeff') ? text[1..] : text;
	}

	public long AlignToLine(long offset)
	{
		offset = Math.Clamp(offset, 0L, Length);
		offset -= offset % Unit;
		long limit = Math.Max(0L, offset - LineSearchLimit);
		limit -= limit % Unit;
		long line = limit;
		foreach (int distance in new[] { 8192, LineSearchLimit })
		{
			long from = Math.Max(limit, offset - distance);
			byte[] data = Read(from, (int)(offset - from));
			int newLine = LastNewLine(data);
			if (newLine >= 0)
			{
				line = from + newLine + Unit;
				break;
			}
			if (from == limit)
			{
				break;
			}
		}
		int length;
		for (; offset - line >= MaxLineBytes; line += length)
		{
			length = LineLength(Read(line, MaxLineBytes + 4));
			if (length == 0 || line + length > offset)
			{
				break;
			}
		}
		return line;
	}

	private int LastNewLine(ReadOnlySpan<byte> data)
	{
		if (Unit == 1)
		{
			return data.LastIndexOf((byte)10);
		}
		for (int i = data.Length - 2; i >= 0; i -= 2)
		{
			if (IsNewLine(data, i))
			{
				return i;
			}
		}
		return -1;
	}

	public long MoveUp(long offset, int lines)
	{
		while (lines > 0 && offset > 0)
		{
			offset = AlignToLine(offset - Unit);
			lines--;
		}
		return offset;
	}

	public long MoveDown(long offset, int lines)
	{
		foreach (ViewLine line in ReadLines(offset, lines))
		{
			if (line.End < Length)
			{
				offset = line.End;
			}
		}
		return offset;
	}

	public Task<long?> FindAsync(string text, long from, bool matchCase, IProgress<double>? progress = null, CancellationToken ct = default(CancellationToken))
	{
		return Task.Run(() => Find(text, from, matchCase, progress, ct), ct);
	}

	public long? Find(string text, long from, bool matchCase, IProgress<double>? progress = null, CancellationToken ct = default(CancellationToken))
	{
		if (text.Length == 0)
		{
			return null;
		}
		byte[] pattern = Encoding.GetBytes(text);
		int overlap = pattern.Length * 3 + 8;
		overlap += overlap % 2;
		long length = Length;
		int minimumLength = (int)Math.Clamp(length - from, 1L, Math.Max(LineSearchLimit, overlap * 2));
		byte[] buffer = ArrayPool<byte>.Shared.Rent(minimumLength);
		try
		{
			long position = from;
			while (position < length)
			{
				ct.ThrowIfCancellationRequested();
				int read = RandomAccess.Read(_handle, buffer, position);
				if (read == 0)
				{
					break;
				}
				Span<byte> block = buffer.AsSpan(0, read);
				int found = (matchCase ? FindBytes(block, pattern) : FindIgnoringCase(block, text));
				if (found >= 0)
				{
					return position + found;
				}
				if (position + read >= length)
				{
					break;
				}
				int step = Math.Max(read - overlap, Unit);
				step -= step % Unit;
				position += step;
				progress?.Report((double)position / (double)length);
			}
			return null;
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(buffer);
		}
	}

	private int FindBytes(ReadOnlySpan<byte> data, ReadOnlySpan<byte> pattern)
	{
		int start = 0;
		while (true)
		{
			int found = data[start..].IndexOf(pattern);
			if (found < 0)
			{
				return -1;
			}
			if ((start + found) % Unit == 0)
			{
				return start + found;
			}
			start += found + 1;
		}
	}

	private int FindIgnoringCase(ReadOnlySpan<byte> data, string text)
	{
		int found = Encoding.GetString(data).IndexOf(text, StringComparison.OrdinalIgnoreCase);
		if (found < 0)
		{
			return -1;
		}
		if (Kind != TextKind.Utf8)
		{
			return found * Unit;
		}
		int bytes = 0;
		Rune rune;
		for (int i = 0; i < found; i += rune.Utf16SequenceLength)
		{
			Rune.DecodeFromUtf8(data[bytes..], out rune, out var bytesConsumed);
			bytes += bytesConsumed;
		}
		return bytes;
	}

	public static string HexRow(long offset, ReadOnlySpan<byte> data)
	{
		StringBuilder row = new StringBuilder(80).Append(offset.ToString("X10")).Append("  ");
		for (int i = 0; i < 16; i++)
		{
			row.Append((i < data.Length) ? data[i].ToString("X2") : "  ").Append(' ');
			if (i == 7)
			{
				row.Append(' ');
			}
		}
		row.Append(' ');
		foreach (byte b in data)
		{
			row.Append(b is >= 32 and < 127 ? (char)b : '.');
		}
		return row.ToString();
	}

	public void Dispose()
	{
		_handle.Dispose();
	}
}

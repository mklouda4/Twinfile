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
			TextKind kind = Kind;
			if ((uint)(kind - 2) > 1u)
			{
				return 1;
			}
			return 2;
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
		byte[] array = new byte[count];
		int num;
		for (int i = 0; i < count; i += num)
		{
			num = RandomAccess.Read(_handle, array.AsSpan(i), offset + i);
			if (num == 0)
			{
				return array[..i];
			}
		}
		return array;
	}

	private void Detect()
	{
		byte[] array = Read(0L, 65536);
		if (array != null && array.Length >= 2 && array[0] == byte.MaxValue && array[1] == 254)
		{
			Kind = TextKind.Utf16Le;
			return;
		}
		if (array != null && array.Length >= 2 && array[0] == 254 && array[1] == byte.MaxValue)
		{
			Kind = TextKind.Utf16Be;
			return;
		}
		LooksBinary = ((ReadOnlySpan<byte>)array.AsSpan()).Contains((byte)0);
		Span<byte> span = array.AsSpan();
		while (!span.IsEmpty)
		{
			if (Rune.DecodeFromUtf8(span, out var _, out var bytesConsumed) != OperationStatus.Done)
			{
				if (span.Length > 3 || array.Length < 65536)
				{
					Kind = TextKind.Windows1250;
				}
				break;
			}
			int num = bytesConsumed;
			span = span.Slice(num, span.Length - num);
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
		List<ViewLine> list = new List<ViewLine>(count);
		long length = Length;
		byte[] array = Array.Empty<byte>();
		long num = offset;
		while (list.Count < count && offset < length)
		{
			int num2 = (int)(offset - num);
			if ((array.Length - num2 < 4096 && num + array.Length < length) || array.Length == 0)
			{
				num = offset;
				num2 = 0;
				array = Read(offset, 65536);
				if (array.Length == 0)
				{
					break;
				}
			}
			int num3 = LineLength(array.AsSpan(num2));
			list.Add(new ViewLine(offset, num3, Decode(array.AsSpan(num2, num3))));
			offset += num3;
		}
		return list;
	}

	private int LineLength(ReadOnlySpan<byte> data)
	{
		int num = Math.Min(data.Length, 4096);
		if (Unit == 1)
		{
			int num2 = data.Slice(0, num).IndexOf((byte)10);
			if (num2 >= 0)
			{
				return num2 + 1;
			}
		}
		else
		{
			for (int i = 0; i + 1 < num; i += 2)
			{
				if (IsNewLine(data, i))
				{
					return i + 2;
				}
			}
		}
		if (num == data.Length)
		{
			return num;
		}
		if (Kind == TextKind.Utf8)
		{
			for (int num3 = num; num3 > num - 4; num3--)
			{
				if ((data[num3] & 0xC0) != 128)
				{
					return num3;
				}
			}
		}
		return num;
	}

	private string Decode(ReadOnlySpan<byte> line)
	{
		string text = Encoding.GetString(line).TrimEnd(new char[2] { '\n', '\r' });
		if (text.Length <= 0 || text[0] != '\ufeff')
		{
			return text;
		}
		string text2 = text;
		return text2.Substring(1, text2.Length - 1);
	}

	public long AlignToLine(long offset)
	{
		offset = Math.Clamp(offset, 0L, Length);
		offset -= offset % Unit;
		long num = Math.Max(0L, offset - 1048576);
		num -= num % Unit;
		long num2 = num;
		int[] array = new int[2] { 8192, 1048576 };
		foreach (int num3 in array)
		{
			long num4 = Math.Max(num, offset - num3);
			byte[] array2 = Read(num4, (int)(offset - num4));
			int num5 = LastNewLine(array2);
			if (num5 >= 0)
			{
				num2 = num4 + num5 + Unit;
				break;
			}
			if (num4 == num)
			{
				break;
			}
		}
		int num6;
		for (; offset - num2 >= 4096; num2 += num6)
		{
			num6 = LineLength(Read(num2, 4100));
			if (num6 == 0 || num2 + num6 > offset)
			{
				break;
			}
		}
		return num2;
	}

	private int LastNewLine(ReadOnlySpan<byte> data)
	{
		if (Unit == 1)
		{
			return data.LastIndexOf((byte)10);
		}
		for (int num = data.Length - 2; num >= 0; num -= 2)
		{
			if (IsNewLine(data, num))
			{
				return num;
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
		foreach (ViewLine item in ReadLines(offset, lines))
		{
			if (item.End < Length)
			{
				offset = item.End;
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
		byte[] bytes = Encoding.GetBytes(text);
		int num = bytes.Length * 3 + 8;
		num += num % 2;
		long length = Length;
		int minimumLength = (int)Math.Clamp(length - from, 1L, Math.Max(1048576, num * 2));
		byte[] array = ArrayPool<byte>.Shared.Rent(minimumLength);
		try
		{
			long num2 = from;
			while (num2 < length)
			{
				ct.ThrowIfCancellationRequested();
				int num3 = RandomAccess.Read(_handle, array, num2);
				if (num3 == 0)
				{
					break;
				}
				Span<byte> span = array.AsSpan(0, num3);
				int num4 = (matchCase ? FindBytes(span, bytes) : FindIgnoringCase(span, text));
				if (num4 >= 0)
				{
					return num2 + num4;
				}
				if (num2 + num3 >= length)
				{
					break;
				}
				int num5 = Math.Max(num3 - num, Unit);
				num5 -= num5 % Unit;
				num2 += num5;
				progress?.Report((double)num2 / (double)length);
			}
			return null;
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(array);
		}
	}

	private int FindBytes(ReadOnlySpan<byte> data, ReadOnlySpan<byte> pattern)
	{
		int num = 0;
		int num3;
		while (true)
		{
			int num2 = num;
			num3 = data.Slice(num2, data.Length - num2).IndexOf(pattern);
			if (num3 < 0)
			{
				return -1;
			}
			if ((num + num3) % Unit == 0)
			{
				break;
			}
			num += num3 + 1;
		}
		return num + num3;
	}

	private int FindIgnoringCase(ReadOnlySpan<byte> data, string text)
	{
		int num = Encoding.GetString(data).IndexOf(text, StringComparison.OrdinalIgnoreCase);
		if (num < 0)
		{
			return -1;
		}
		if (Kind != TextKind.Utf8)
		{
			return num * Unit;
		}
		int num2 = 0;
		Rune result;
		for (int i = 0; i < num; i += result.Utf16SequenceLength)
		{
			int num3 = num2;
			Rune.DecodeFromUtf8(data.Slice(num3, data.Length - num3), out result, out var bytesConsumed);
			num2 += bytesConsumed;
		}
		return num2;
	}

	public static string HexRow(long offset, ReadOnlySpan<byte> data)
	{
		StringBuilder stringBuilder = new StringBuilder(80).Append(offset.ToString("X10")).Append("  ");
		for (int i = 0; i < 16; i++)
		{
			stringBuilder.Append((i < data.Length) ? data[i].ToString("X2") : "  ").Append(' ');
			if (i == 7)
			{
				stringBuilder.Append(' ');
			}
		}
		stringBuilder.Append(' ');
		ReadOnlySpan<byte> readOnlySpan = data;
		for (int j = 0; j < readOnlySpan.Length; j++)
		{
			byte b = readOnlySpan[j];
			stringBuilder.Append((char)((b >= 32 && b < 127) ? b : 46));
		}
		return stringBuilder.ToString();
	}

	public void Dispose()
	{
		_handle.Dispose();
	}
}

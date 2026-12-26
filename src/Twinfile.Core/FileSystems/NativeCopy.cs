using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Twinfile.Core.FileSystems;

/// <summary>
/// Kopírování přímo ve Windows. Je rychlejší než čtení a zápis v programu, na síti umí kopírovat server sám
/// a zůstanou atributy i značka „staženo z internetu“.
/// </summary>
internal static class NativeCopy
{
	private const uint FailIfExists = 1u;

	private const uint AllowDecrypted = 8u;

	private const int RequestAborted = 1235;

	private delegate uint Progress(long total, long done, long streamSize, long streamDone, uint stream, uint reason, nint source, nint target, nint data);

	/// <summary>Existující cíl nepřepíše, skončí <see cref="AlreadyExists"/>.</summary>
	public static void Copy(string source, string target, Action<long>? onProgress, CancellationToken ct)
	{
		Progress? progress = onProgress == null ? null : (_, done, _, _, _, _, _, _, _) =>
		{
			onProgress(done);
			return ct.IsCancellationRequested ? 1u : 0u;
		};
		int cancel = 0;
		bool copied = CopyFileExW(Long(source), Long(target), progress, 0, ref cancel, FailIfExists | AllowDecrypted);
		int error = Marshal.GetLastPInvokeError();
		GC.KeepAlive(progress);
		if (copied)
		{
			return;
		}
		if (error == RequestAborted)
		{
			ct.ThrowIfCancellationRequested();
		}
		throw new IOException(new Win32Exception(error).Message, unchecked((int)0x80070000) | error);
	}

	/// <summary>Cíl vznikl až po kontrole, například ho mezitím vytvořil souběžně kopírovaný soubor.</summary>
	public static bool AlreadyExists(IOException ex) => (ex.HResult & 0xFFFF) is 80 or 183;

	/// <summary>Má disk pohyblivé hlavy? Souběžné kopírování by ho pak zpomalilo. Když to nejde zjistit, ne.</summary>
	public static bool IsSpinning(string path)
	{
		string? root = Path.GetPathRoot(Path.GetFullPath(path));
		if (!OperatingSystem.IsWindows() || root is not { Length: 3 } || root[1] != ':')
		{
			return false;
		}
		using SafeFileHandle disk = CreateFileW(@"\\.\" + root[..2], 0u, 7u, 0, 3u, 0u, 0);
		// STORAGE_PROPERTY_QUERY: StorageDeviceSeekPenaltyProperty (7), PropertyStandardQuery (0).
		int[] query = { 7, 0, 0 };
		byte[] answer = new byte[12];
		return !disk.IsInvalid && DeviceIoControl(disk, 0x2D1400u, query, 12, answer, answer.Length, out int length, 0) && length >= 9 && answer[8] != 0;
	}

	private static string Long(string path)
	{
		if (path.Length < 240 || path.StartsWith(@"\\?\", StringComparison.Ordinal))
		{
			return path;
		}
		return path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
	}

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool CopyFileExW(string source, string target, Progress? progress, nint data, ref int cancel, uint flags);

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

	[DllImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool DeviceIoControl(SafeFileHandle device, uint code, int[] input, int inputSize, byte[] output, int outputSize, out int returned, nint overlapped);
}

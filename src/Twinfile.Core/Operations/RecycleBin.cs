using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Localization;

namespace Twinfile.Core.Operations;

public static class RecycleBin
{
	[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
	private struct ShFileOpStruct
	{
		public nint Hwnd;

		public uint Func;

		[MarshalAs(UnmanagedType.LPWStr)]
		public string From;

		[MarshalAs(UnmanagedType.LPWStr)]
		public string? To;

		public ushort Flags;

		[MarshalAs(UnmanagedType.Bool)]
		public bool Aborted;

		public nint NameMappings;

		[MarshalAs(UnmanagedType.LPWStr)]
		public string? ProgressTitle;
	}

	public static bool IsSupported => OperatingSystem.IsWindows();

	/// <summary>Koš mají jen pevné disky. Na síti, na serveru ani v archivu není.</summary>
	public static bool IsAvailable(Location location)
	{
		return IsSupported && location.FileSystem is LocalFileSystem && LocalFileSystem.IsOnFixedDisk(location.Path);
	}

	[DllImport("shell32.dll", CharSet = CharSet.Unicode)]
	private static extern int SHFileOperationW(ref ShFileOpStruct op);

	public static Task SendAsync(IReadOnlyCollection<string> paths)
	{
		return Task.Run(() =>
		{
			if (!IsSupported)
			{
				throw new PlatformNotSupportedException();
			}
			ShFileOpStruct op = new ShFileOpStruct
			{
				Func = 3u,
				From = string.Join('\0', paths) + "\0\0",
				Flags = 17492
			};
			int num = SHFileOperationW(ref op);
			if (num != 0)
			{
				throw new IOException(L.F($"Přesun do koše selhal (kód 0x{num:X})."));
			}
			if (op.Aborted)
			{
				throw new OperationCanceledException();
			}
		});
	}
}

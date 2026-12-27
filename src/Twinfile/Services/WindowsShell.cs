using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Twinfile.Core.Localization;

namespace Twinfile.App.Services;

public static class WindowsShell
{
	private sealed class NativeMenu : IDisposable
	{
		private readonly TopLevel? _owner;

		private readonly string _directory;

		private readonly List<nint> _pidls = new List<nint>();

		private readonly List<IShellFolder> _folders = new List<IShellFolder>();

		private readonly nint _menu;

		private readonly IContextMenu _shell;

		public NativeMenu(TopLevel? owner, IReadOnlyList<string> paths, bool extended)
		{
			_owner = owner;
			_directory = Path.GetDirectoryName(paths[0]) ?? paths[0];
			_menu = CreatePopupMenu();
			try
			{
				IShellFolder? shellFolder = null;
				nint[] array = new nint[paths.Count];
				Guid id = typeof(IShellFolder).GUID;
				for (int i = 0; i < paths.Count; i++)
				{
					Check(SHParseDisplayName(paths[i], IntPtr.Zero, out var pidl, 0u, out var _));
					_pidls.Add(pidl);
					Check(SHBindToParent(pidl, ref id, out IShellFolder folder, out array[i]));
					_folders.Add(folder);
					shellFolder ??= folder;
				}
				Guid id2 = typeof(IContextMenu).GUID;
				Check(shellFolder!.GetUIObjectOf(Handle(owner), (uint)array.Length, array, ref id2, IntPtr.Zero, out object menu));
				_shell = (IContextMenu)menu;
				Check(_shell.QueryContextMenu(_menu, 0u, FirstId, LastId, (uint)(0x10 | (extended ? 0x100 : 0))));
			}
			catch
			{
				Dispose();
				throw;
			}
		}

		public bool Show()
		{
			nint window = Handle(_owner);
			GetCursorPos(out var point);
			Win32Properties.AddWndProcHookCallback(_owner!, OnMessage);
			uint chosen;
			try
			{
				SetForegroundWindow(window);
				chosen = TrackPopupMenuEx(_menu, 258u, point.X, point.Y, window, IntPtr.Zero);
			}
			finally
			{
				Win32Properties.RemoveWndProcHookCallback(_owner!, OnMessage);
			}
			if (chosen == 0)
			{
				return false;
			}
			if (Verb(chosen - 1) == "rename")
			{
				return true;
			}
			Invoke((nint)(chosen - 1), point);
			return false;
		}

		public List<ShellMenuItem> Read()
		{
			return Read(_menu, 0);
		}

		private List<ShellMenuItem> Read(nint menu, int depth)
		{
			List<ShellMenuItem> items = new List<ShellMenuItem>();
			int count = GetMenuItemCount(menu);
			for (int i = 0; i < count; i++)
			{
				(MenuItemInfo info, string text) = ItemAt(menu, i);
				if ((info.Type & Separator) != 0)
				{
					items.Add(new ShellMenuItem("", "", false, false, null, []));
				}
				// Bez textu je jen položka, kterou si program kreslí sám. Ta je vidět v původním menu.
				else if (text != "" && depth < MaxDepth)
				{
					List<ShellMenuItem> children = new List<ShellMenuItem>();
					if (info.Submenu != IntPtr.Zero)
					{
						Fill(info.Submenu, i);
						children = Read(info.Submenu, depth + 1);
						if (children.Count == 0)
						{
							continue;
						}
					}
					string verb = depth == 0 && info.Submenu == IntPtr.Zero && info.Id is >= FirstId and <= LastId ? Verb(info.Id - FirstId) : "";
					items.Add(new ShellMenuItem(text, verb, (info.State & Disabled) == 0, (info.State & Checked) != 0, ReadIcon(info.Bitmap), children));
				}
			}
			return items;
		}

		/// <summary>Spustí položku přečtenou z jiného menu nad stejnými soubory. Pořadí se mezitím mohlo změnit, proto se hledá podle textu.</summary>
		/// <param name="path">Popisky od první úrovně, u stejných i kolikátá to je.</param>
		public void Invoke(IReadOnlyList<(string Text, int Order)> path)
		{
			nint menu = _menu;
			for (int level = 0; level < path.Count; level++)
			{
				int order = 0;
				int index = Enumerable.Range(0, GetMenuItemCount(menu)).FirstOrDefault(i => ItemAt(menu, i).Text == path[level].Text && order++ == path[level].Order, -1);
				if (index < 0)
				{
					break;
				}
				MenuItemInfo info = ItemAt(menu, index).Info;
				if (level == path.Count - 1 && info.Submenu == IntPtr.Zero)
				{
					GetCursorPos(out var point);
					Invoke((nint)(info.Id - FirstId), point);
					return;
				}
				Fill(info.Submenu, index);
				menu = info.Submenu;
			}
			throw new IOException(L.T("Tuhle položku už Windows nenabízí."));
		}

		/// <summary>Některé podnabídky program naplní, až když se otevírají.</summary>
		private void Fill(nint submenu, int index)
		{
			bool handled = false;
			OnMessage(IntPtr.Zero, InitMenuPopup, submenu, index, ref handled);
		}

		private static (MenuItemInfo Info, string Text) ItemAt(nint menu, int index)
		{
			const int length = 512;
			nint buffer = Marshal.AllocHGlobal(length * 2);
			try
			{
				Marshal.WriteInt16(buffer, 0);
				// Stav, číslo, podnabídka, text, obrázek a typ.
				MenuItemInfo info = new MenuItemInfo { Size = Marshal.SizeOf<MenuItemInfo>(), Mask = 0x1C7, Text = buffer, Length = length };
				return GetMenuItemInfoW(menu, (uint)index, true, ref info) ? (info, Marshal.PtrToStringUni(buffer) ?? "") : (default, "");
			}
			finally
			{
				Marshal.FreeHGlobal(buffer);
			}
		}

		/// <summary>Na vlákně, které hned skončí, se objekty musí uvolnit dřív než ono.</summary>
		public void Release()
		{
			Dispose();
			if (OperatingSystem.IsWindows())
			{
				Marshal.FinalReleaseComObject(_shell);
				foreach (IShellFolder folder in _folders)
				{
					Marshal.ReleaseComObject(folder);
				}
			}
		}

		public void InvokeVerb(string verb)
		{
			nint text = Marshal.StringToHGlobalAnsi(verb);
			try
			{
				Invoke(text, default, verb);
			}
			finally
			{
				Marshal.FreeHGlobal(text);
			}
		}

		private void Invoke(nint verb, NativePoint at, string? name = null)
		{
			nint wide = ((name == null) ? verb : Marshal.StringToHGlobalUni(name));
			try
			{
				InvokeInfo info = new InvokeInfo
				{
					Size = Marshal.SizeOf<InvokeInfo>(),
					Mask = (uint)(0x4000 | ((name == null) ? 536870912 : 0)),
					Window = Handle(_owner),
					Verb = verb,
					VerbWide = wide,
					Directory = _directory,
					DirectoryWide = _directory,
					Show = 1,
					At = at
				};
				int code = _shell.InvokeCommand(ref info);
				if (code is not (OperationAborted or OperationCancelled))
				{
					Check(code);
				}
			}
			finally
			{
				if (name != null)
				{
					Marshal.FreeHGlobal(wide);
				}
			}
		}

		private string Verb(uint index)
		{
			nint buffer = Marshal.AllocHGlobal(520);
			try
			{
				Marshal.WriteInt16(buffer, 0);
				return (_shell.GetCommandString((nint)index, 4u, IntPtr.Zero, buffer, 260u) == 0) ? (Marshal.PtrToStringUni(buffer) ?? "") : "";
			}
			finally
			{
				Marshal.FreeHGlobal(buffer);
			}
		}

		private nint OnMessage(nint window, uint message, nint w, nint l, ref bool handled)
		{
			if (message is not (DrawItem or MeasureItem or InitMenuPopup or MenuChar))
			{
				return IntPtr.Zero;
			}
			if (_shell is IContextMenu3 contextMenu)
			{
				if (contextMenu.HandleMenuMsg2(message, w, l, out var result) != 0)
				{
					return IntPtr.Zero;
				}
				handled = true;
				return message switch
				{
					InitMenuPopup => IntPtr.Zero, 
					MenuChar => result, 
					_ => 1, 
				};
			}
			if (_shell is IContextMenu2 contextMenu2 && message != MenuChar && contextMenu2.HandleMenuMsg(message, w, l) == 0)
			{
				handled = true;
				return message == InitMenuPopup ? IntPtr.Zero : 1;
			}
			return IntPtr.Zero;
		}

		public void Dispose()
		{
			DestroyMenu(_menu);
			foreach (nint pidl in _pidls)
			{
				Marshal.FreeCoTaskMem(pidl);
			}
			_pidls.Clear();
		}

		private static void Check(int code)
		{
			if (code < 0)
			{
				Marshal.ThrowExceptionForHR(code);
			}
		}
	}

	private struct MenuItemInfo
	{
		public int Size;

		public uint Mask;

		public uint Type;

		public uint State;

		public uint Id;

		public nint Submenu;

		public nint CheckedBitmap;

		public nint UncheckedBitmap;

		public nint Data;

		public nint Text;

		public int Length;

		public nint Bitmap;
	}

	private struct NativeBitmap
	{
		public int Type;

		public int Width;

		public int Height;

		public int Stride;

		public ushort Planes;

		public ushort BitsPerPixel;

		public nint Bits;
	}

	private struct BitmapHeader
	{
		public int Size;

		public int Width;

		public int Height;

		public ushort Planes;

		public ushort BitCount;

		public uint Compression;

		public uint ImageSize;

		public int HorizontalResolution;

		public int VerticalResolution;

		public uint UsedColors;

		public uint ImportantColors;
	}

	private struct LastInput
	{
		public uint Size;

		public uint Time;
	}

	private struct NativePoint
	{
		public int X;

		public int Y;
	}

	[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
	private struct ShellExecuteInfo
	{
		public int Size;

		public uint Mask;

		public nint Window;

		[MarshalAs(UnmanagedType.LPWStr)]
		public string? Verb;

		[MarshalAs(UnmanagedType.LPWStr)]
		public string? File;

		[MarshalAs(UnmanagedType.LPWStr)]
		public string? Parameters;

		[MarshalAs(UnmanagedType.LPWStr)]
		public string? Directory;

		public int Show;

		public nint Instance;

		public nint IdList;

		[MarshalAs(UnmanagedType.LPWStr)]
		public string? Class;

		public nint ClassKey;

		public uint HotKey;

		public nint Icon;

		public nint Process;
	}

#pragma warning disable CS0649 // Rozložení určuje Windows, nevyplněná pole zůstávají nulová.
	private struct InvokeInfo
	{
		public int Size;

		public uint Mask;

		public nint Window;

		public nint Verb;

		[MarshalAs(UnmanagedType.LPStr)]
		public string? Parameters;

		[MarshalAs(UnmanagedType.LPStr)]
		public string? Directory;

		public int Show;

		public uint HotKey;

		public nint Icon;

		[MarshalAs(UnmanagedType.LPStr)]
		public string? Title;

		public nint VerbWide;

		[MarshalAs(UnmanagedType.LPWStr)]
		public string? ParametersWide;

		[MarshalAs(UnmanagedType.LPWStr)]
		public string? DirectoryWide;

		[MarshalAs(UnmanagedType.LPWStr)]
		public string? TitleWide;

		public NativePoint At;
	}
#pragma warning restore CS0649

	[ComImport]
	[Guid("000214E6-0000-0000-C000-000000000046")]
	[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	private interface IShellFolder
	{
		[PreserveSig]
		int ParseDisplayName(nint window, nint context, nint name, nint eaten, nint pidl, nint attributes);

		[PreserveSig]
		int EnumObjects(nint window, int flags, nint result);

		[PreserveSig]
		int BindToObject(nint pidl, nint context, nint id, nint result);

		[PreserveSig]
		int BindToStorage(nint pidl, nint context, nint id, nint result);

		[PreserveSig]
		int CompareIDs(nint param, nint first, nint second);

		[PreserveSig]
		int CreateViewObject(nint window, nint id, nint result);

		[PreserveSig]
		int GetAttributesOf(uint count, nint pidls, nint attributes);

		[PreserveSig]
		int GetUIObjectOf(nint window, uint count, [MarshalAs(UnmanagedType.LPArray)] nint[] pidls, ref Guid id, nint reserved, [MarshalAs(UnmanagedType.IUnknown)] out object result);
	}

	[ComImport]
	[Guid("000214E4-0000-0000-C000-000000000046")]
	[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	private interface IContextMenu
	{
		[PreserveSig]
		int QueryContextMenu(nint menu, uint index, uint first, uint last, uint flags);

		[PreserveSig]
		int InvokeCommand(ref InvokeInfo info);

		[PreserveSig]
		int GetCommandString(nint id, uint type, nint reserved, nint buffer, uint length);
	}

	[ComImport]
	[Guid("000214F4-0000-0000-C000-000000000046")]
	[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	private interface IContextMenu2
	{
		[PreserveSig]
		int QueryContextMenu(nint menu, uint index, uint first, uint last, uint flags);

		[PreserveSig]
		int InvokeCommand(ref InvokeInfo info);

		[PreserveSig]
		int GetCommandString(nint id, uint type, nint reserved, nint buffer, uint length);

		[PreserveSig]
		int HandleMenuMsg(uint message, nint w, nint l);
	}

	[ComImport]
	[Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719")]
	[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	private interface IContextMenu3
	{
		[PreserveSig]
		int QueryContextMenu(nint menu, uint index, uint first, uint last, uint flags);

		[PreserveSig]
		int InvokeCommand(ref InvokeInfo info);

		[PreserveSig]
		int GetCommandString(nint id, uint type, nint reserved, nint buffer, uint length);

		[PreserveSig]
		int HandleMenuMsg(uint message, nint w, nint l);

		[PreserveSig]
		int HandleMenuMsg2(uint message, nint w, nint l, out nint result);
	}

	private const uint FirstId = 1u;

	private const uint LastId = 32767u;

	/// <summary>Uživatel akci zrušil (E_ABORT a HRESULT z ERROR_CANCELLED).</summary>
	private const int OperationAborted = -2147467260;

	private const int OperationCancelled = -2147023673;

	private const uint DrawItem = 0x2B;

	private const uint MeasureItem = 0x2C;

	private const uint InitMenuPopup = 0x117;

	private const uint MenuChar = 0x120;

	private const uint Separator = 0x800;

	private const uint Disabled = 0x3;

	private const uint Checked = 0x8;

	private const int MaxDepth = 4;

	private static volatile bool _menuLoaded;

	public static void ShowProperties(TopLevel owner, IReadOnlyList<string> paths)
	{
		if (paths.Count == 1)
		{
			Execute(owner, paths[0], "properties");
			return;
		}
		using NativeMenu nativeMenu = new NativeMenu(owner, paths, extended: false);
		nativeMenu.InvokeVerb("properties");
	}

	public static void OpenWith(TopLevel owner, string path)
	{
		Execute(owner, path, "openas");
	}

	public static void RunAsAdministrator(TopLevel owner, string path)
	{
		Execute(owner, path, "runas");
	}

	private static void Execute(TopLevel owner, string path, string verb)
	{
		ShellExecuteInfo info = new ShellExecuteInfo
		{
			Size = Marshal.SizeOf<ShellExecuteInfo>(),
			Mask = 16396u,
			Window = Handle(owner),
			Verb = verb,
			File = path,
			Directory = Path.GetDirectoryName(path),
			Show = 1
		};
		if (!ShellExecuteExW(ref info))
		{
			int error = Marshal.GetLastWin32Error();
			if (error != 1223)
			{
				throw new Win32Exception(error);
			}
		}
	}

	public static bool ShowMenu(TopLevel owner, IReadOnlyList<string> paths, bool extended)
	{
		using NativeMenu nativeMenu = new NativeMenu(owner, paths, extended);
		return nativeMenu.Show();
	}

	/// <summary>
	/// Položky menu Windows. Ptá se všech programů, které do něj přispívají, a to může trvat i přes půl sekundy,
	/// proto na vlastním vlákně.
	/// </summary>
	public static Task<IReadOnlyList<ShellMenuItem>> ReadMenuAsync(IReadOnlyList<string> paths)
	{
		TaskCompletionSource<IReadOnlyList<ShellMenuItem>> result = new TaskCompletionSource<IReadOnlyList<ShellMenuItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
		if (!OperatingSystem.IsWindows())
		{
			throw new PlatformNotSupportedException();
		}
		Thread thread = new Thread(() =>
		{
			try
			{
				// V prvním menu po spuštění chybí programy, které se nestihly načíst. Napodruhé už tam jsou.
				if (!_menuLoaded)
				{
					ReadOnce();
					_menuLoaded = true;
				}
				result.SetResult(ReadOnce());
			}
			catch (Exception ex)
			{
				result.TrySetException(ex);
			}
		})
		{ IsBackground = true, Name = "Menu Windows" };
		thread.SetApartmentState(ApartmentState.STA);
		thread.Start();
		return result.Task;

		List<ShellMenuItem> ReadOnce()
		{
			NativeMenu menu = new NativeMenu(null, paths, extended: false);
			try
			{
				return menu.Read();
			}
			finally
			{
				menu.Release();
			}
		}
	}

	public static void InvokeMenu(TopLevel owner, IReadOnlyList<string> paths, IReadOnlyList<(string Text, int Order)> item)
	{
		using NativeMenu nativeMenu = new NativeMenu(owner, paths, extended: false);
		nativeMenu.Invoke(item);
	}

	private static ShellMenuIcon? ReadIcon(nint handle)
	{
		// Malá čísla a -1 nejsou obrázky, ale značky předdefinovaných ikon Windows.
		if (handle is >= -1 and <= 11 || GetObjectW(handle, Marshal.SizeOf<NativeBitmap>(), out NativeBitmap bitmap) == 0 || bitmap.Width is <= 0 or > 256 || bitmap.Height is <= 0 or > 256)
		{
			return null;
		}
		byte[] pixels = new byte[bitmap.Width * bitmap.Height * 4];
		// Záporná výška znamená řádky shora dolů.
		BitmapHeader header = new BitmapHeader { Size = Marshal.SizeOf<BitmapHeader>(), Width = bitmap.Width, Height = -bitmap.Height, Planes = 1, BitCount = 32 };
		nint screen = GetDC(IntPtr.Zero);
		try
		{
			if (GetDIBits(screen, handle, 0u, (uint)bitmap.Height, pixels, ref header, 0u) == 0)
			{
				return null;
			}
		}
		finally
		{
			ReleaseDC(IntPtr.Zero, screen);
		}
		return new ShellMenuIcon(pixels, bitmap.Width, bitmap.Height);
	}

	/// <summary>Jak dlouho se nikdo nedotkl klávesnice ani myši, a to v žádném programu.</summary>
	public static TimeSpan IdleTime
	{
		get
		{
			LastInput input = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
			return OperatingSystem.IsWindows() && GetLastInputInfo(ref input) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - input.Time)) : TimeSpan.Zero;
		}
	}

	private static nint Handle(TopLevel? owner)
	{
		return owner?.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
	}

	[DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern bool ShellExecuteExW(ref ShellExecuteInfo info);

	[DllImport("shell32.dll", CharSet = CharSet.Unicode)]
	private static extern int SHParseDisplayName(string name, nint context, out nint pidl, uint attributes, out uint result);

	[DllImport("shell32.dll")]
	private static extern int SHBindToParent(nint pidl, ref Guid id, [MarshalAs(UnmanagedType.Interface)] out IShellFolder folder, out nint child);

	[DllImport("user32.dll")]
	private static extern bool GetLastInputInfo(ref LastInput input);

	[DllImport("user32.dll")]
	private static extern nint CreatePopupMenu();

	[DllImport("user32.dll")]
	private static extern int GetMenuItemCount(nint menu);

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	private static extern bool GetMenuItemInfoW(nint menu, uint item, bool byPosition, ref MenuItemInfo info);

	[DllImport("gdi32.dll")]
	private static extern int GetObjectW(nint handle, int size, out NativeBitmap bitmap);

	[DllImport("gdi32.dll")]
	private static extern int GetDIBits(nint context, nint bitmap, uint start, uint lines, byte[] pixels, ref BitmapHeader header, uint usage);

	[DllImport("user32.dll")]
	private static extern nint GetDC(nint window);

	[DllImport("user32.dll")]
	private static extern int ReleaseDC(nint window, nint context);

	[DllImport("user32.dll")]
	private static extern bool DestroyMenu(nint menu);

	[DllImport("user32.dll")]
	private static extern uint TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint window, nint parameters);

	[DllImport("user32.dll")]
	private static extern bool GetCursorPos(out NativePoint point);

	[DllImport("user32.dll")]
	private static extern bool SetForegroundWindow(nint window);
}

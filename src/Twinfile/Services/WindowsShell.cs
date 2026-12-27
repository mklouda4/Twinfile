using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace Twinfile.App.Services;

public static class WindowsShell
{
	private sealed class NativeMenu : IDisposable
	{
		private readonly TopLevel _owner;

		private readonly string _directory;

		private readonly List<nint> _pidls = new List<nint>();

		private readonly nint _menu;

		private readonly IContextMenu _shell;

		public NativeMenu(TopLevel owner, IReadOnlyList<string> paths, bool extended)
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
			Win32Properties.AddWndProcHookCallback(_owner, OnMessage);
			uint chosen;
			try
			{
				SetForegroundWindow(window);
				chosen = TrackPopupMenuEx(_menu, 258u, point.X, point.Y, window, IntPtr.Zero);
			}
			finally
			{
				Win32Properties.RemoveWndProcHookCallback(_owner, OnMessage);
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

	/// <summary>Jak dlouho se nikdo nedotkl klávesnice ani myši, a to v žádném programu.</summary>
	public static TimeSpan IdleTime
	{
		get
		{
			LastInput input = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
			return OperatingSystem.IsWindows() && GetLastInputInfo(ref input) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - input.Time)) : TimeSpan.Zero;
		}
	}

	private static nint Handle(TopLevel owner)
	{
		return owner.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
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
	private static extern bool DestroyMenu(nint menu);

	[DllImport("user32.dll")]
	private static extern uint TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint window, nint parameters);

	[DllImport("user32.dll")]
	private static extern bool GetCursorPos(out NativePoint point);

	[DllImport("user32.dll")]
	private static extern bool SetForegroundWindow(nint window);
}

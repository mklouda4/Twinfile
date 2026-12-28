using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Twinfile.App.Services;

/// <summary>
/// Zachytí Win+E, dokud Twinfile běží. Windows 11 26H2 otevírá Průzkumníka přímo a příkaz v registru
/// (<see cref="ExplorerReplacement"/>) přeskočí. RegisterHotKey použít nejde, zkratku už drží Průzkumník.
/// </summary>
public sealed class WinEHotkey : IDisposable
{
	private const int KeyboardLowLevel = 13;

	private const uint Quit = 0x0012;

	private const int KeyE = 0x45;

	/// <summary>Nepřiřazená klávesa. Windows díky ní nevidí samotný stisk Win a neotevřou nabídku Start.</summary>
	private const ushort Mask = 0xE8;

	private readonly Action _pressed;

	private readonly WinEKeys _keys = new WinEKeys();

	// Windows si drží jen ukazatel, bez odkazu by delegáta uklidil GC.
	private readonly HookProc _proc;

	private readonly Thread _thread;

	private readonly ManualResetEventSlim _ready = new ManualResetEventSlim();

	private uint _threadId;

	private nint _hook;

	private WinEHotkey(Action pressed)
	{
		_pressed = pressed;
		_proc = OnKey;
		// Vlastní vlákno: čeká na něj každý stisk klávesy ve Windows, zaneprázdněné okno by psaní zdrželo.
		_thread = new Thread(Run) { IsBackground = true, Name = "Win+E", Priority = ThreadPriority.AboveNormal };
		_thread.Start();
		_ready.Wait();
	}

	/// <summary>Null mimo Windows, nebo když zachytávání Windows nepovolí. Akce se volá z jiného vlákna.</summary>
	public static WinEHotkey? Start(Action pressed)
	{
		if (!OperatingSystem.IsWindows())
		{
			return null;
		}
		WinEHotkey hotkey = new WinEHotkey(pressed);
		if (hotkey._hook != 0)
		{
			return hotkey;
		}
		hotkey.Dispose();
		return null;
	}

	private void Run()
	{
		_threadId = GetCurrentThreadId();
		_hook = SetWindowsHookEx(KeyboardLowLevel, _proc, GetModuleHandle(null), 0);
		// Založí frontu zpráv, bez ní by se ztratil pokyn ke konci.
		PeekMessage(out _, 0, 0, 0, 0);
		_ready.Set();
		if (_hook == 0)
		{
			return;
		}
		while (GetMessage(out _, 0, 0, 0) > 0)
		{
		}
		UnhookWindowsHookEx(_hook);
	}

	private nint OnKey(int code, nint message, nint data)
	{
		if (code >= 0)
		{
			int key = Marshal.ReadInt32(data);
			// Sudé zprávy (WM_KEYDOWN, WM_SYSKEYDOWN) jsou stisk, liché uvolnění.
			bool down = (message & 1) == 0;
			if (key == KeyE)
			{
				bool win = IsDown(0x5B) || IsDown(0x5C);
				bool other = IsDown(0x10) || IsDown(0x11) || IsDown(0x12);
				WinEKeys.Result result = _keys.Handle(down, win, other);
				if (result == WinEKeys.Result.Open)
				{
					// Zároveň dá Twinfile právo přijít do popředí.
					PressMask();
					_pressed();
				}
				if (result != WinEKeys.Result.Pass)
				{
					return 1;
				}
			}
		}
		return CallNextHookEx(0, code, message, data);
	}

	private static bool IsDown(int key)
	{
		return (GetAsyncKeyState(key) & 0x8000) != 0;
	}

	private static void PressMask()
	{
		Input[] inputs =
		[
			new Input { Type = 1, Key = Mask },
			new Input { Type = 1, Key = Mask, Flags = 2 }
		];
		SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
	}

	public void Dispose()
	{
		PostThreadMessage(_threadId, Quit, 0, 0);
		_thread.Join(1000);
		_ready.Dispose();
	}

	private delegate nint HookProc(int code, nint message, nint data);

	/// <summary>INPUT s klávesou. Velikost odpovídá 64bitovým Windows, jiné Twinfile nepodporuje.</summary>
	[StructLayout(LayoutKind.Explicit, Size = 40)]
	private struct Input
	{
		[FieldOffset(0)]
		public uint Type;

		[FieldOffset(8)]
		public ushort Key;

		[FieldOffset(12)]
		public uint Flags;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct Message
	{
		public nint Window;

		public uint Id;

		public nint WParam;

		public nint LParam;

		public uint Time;

		public int X;

		public int Y;
	}

	[DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
	private static extern nint SetWindowsHookEx(int kind, HookProc proc, nint module, uint thread);

	[DllImport("user32.dll")]
	private static extern bool UnhookWindowsHookEx(nint hook);

	[DllImport("user32.dll")]
	private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);

	[DllImport("user32.dll", EntryPoint = "GetMessageW")]
	private static extern int GetMessage(out Message message, nint window, uint first, uint last);

	[DllImport("user32.dll", EntryPoint = "PeekMessageW")]
	private static extern bool PeekMessage(out Message message, nint window, uint first, uint last, uint remove);

	[DllImport("user32.dll", EntryPoint = "PostThreadMessageW")]
	private static extern bool PostThreadMessage(uint thread, uint message, nint wParam, nint lParam);

	[DllImport("user32.dll")]
	private static extern short GetAsyncKeyState(int key);

	[DllImport("user32.dll", SetLastError = true)]
	private static extern uint SendInput(uint count, Input[] inputs, int size);

	[DllImport("kernel32.dll")]
	private static extern uint GetCurrentThreadId();

	[DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)]
	private static extern nint GetModuleHandle(string? name);
}

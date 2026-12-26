using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Input;
using Avalonia.Threading;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Operations;

namespace Twinfile.App.Services;

/// <summary>
/// Přetažení souborů, které na disku ještě nejsou (z archivu nebo ze serveru), do jiných programů. Avalonia umí
/// předat jen hotové soubory, proto vlastní OLE objekt: cesty zná předem, ale soubory připraví až po puštění myši.
/// </summary>
public static class ShellDrag
{
	private const int Copy = 1;

	private const int Move = 2;

	/// <summary>Vrátí se, až uživatel pustí myš. Příprava souborů a kopírování v cíli můžou ještě běžet.</summary>
	public static void Start(PointerPressedEventArgs press, DelayedFiles files)
	{
		press.Pointer.Capture(null);
		// Přesun je povolený kvůli panelům v Twinfile. Jiný program by přesunul jen dočasné soubory, zdroj zůstane.
		int result = DoDragDrop(files, new Source(files), Copy | Move, out _);
		if (result < 0)
		{
			Marshal.ThrowExceptionForHR(result);
		}
	}

	/// <summary>
	/// Kde soubory po přípravě budou. Jména posílá server nebo archiv, takže „C:\…“ nebo „..\…“ by jinému programu
	/// podstrčilo cizí soubor z disku. Taková jména vynechá; při přípravě je kopírování ohlásí jako chybu.
	/// </summary>
	public static IReadOnlyList<string> Paths(string folder, IEnumerable<string> names)
	{
		return names.Where(IsSafe).Select(n => Path.Combine(folder, n)).ToList();
	}

	private static bool IsSafe(string name)
	{
		try
		{
			CopyEngine.CheckName(LocalFileSystem.Instance, name);
			return true;
		}
		catch (IOException)
		{
			return false;
		}
	}

	[ComImport]
	[Guid("00000121-0000-0000-C000-000000000046")]
	[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	private interface IDropSource
	{
		[PreserveSig]
		int QueryContinueDrag([MarshalAs(UnmanagedType.Bool)] bool escape, uint keys);

		[PreserveSig]
		int GiveFeedback(uint effect);
	}

	private sealed class Source(DelayedFiles files) : IDropSource
	{
		private const uint LeftButton = 1u;

		public int QueryContinueDrag(bool escape, uint keys)
		{
			if (escape)
			{
				return 0x00040101; // DRAGDROP_S_CANCEL
			}
			if ((keys & LeftButton) != 0)
			{
				return 0;
			}
			files.Dropped = true;
			return 0x00040100; // DRAGDROP_S_DROP
		}

		public int GiveFeedback(uint effect) => 0x00040102; // DRAGDROP_S_USEDEFAULTCURSORS
	}

	[DllImport("ole32.dll")]
	private static extern int DoDragDrop(IDataObject data, IDropSource source, int allowed, out int effect);
}

/// <summary>Díky němu Průzkumník čeká na soubory na pozadí a během stahování ze serveru nezamrzne.</summary>
[ComVisible(true)]
[Guid("3D8B0590-F691-11d2-8EA9-006097DF5BD4")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IDataObjectAsyncCapability
{
	void SetAsyncMode([MarshalAs(UnmanagedType.Bool)] bool enabled);

	void GetAsyncMode([MarshalAs(UnmanagedType.Bool)] out bool enabled);

	void StartOperation(IBindCtx? reserved);

	void InOperation([MarshalAs(UnmanagedType.Bool)] out bool running);

	void EndOperation(int result, IBindCtx? reserved, uint effects);
}

/// <param name="paths">Kde soubory a složky budou.</param>
/// <param name="prepare">Připraví je; zavolá se nejvýš jednou a až po puštění.</param>
[ComVisible(true)]
public sealed class DelayedFiles(IReadOnlyList<string> paths, Func<Task> prepare) : IDataObject, IDataObjectAsyncCapability
{
	private const short FileDrop = 15; // CF_HDROP

	private const int BadFormat = unchecked((int)0x80040064); // DV_E_FORMATETC

	private const int NotImplemented = unchecked((int)0x80004001);

	private const int NoAdvise = unchecked((int)0x80040003);

	private const int Cancelled = unchecked((int)0x800704C7);

	private static readonly short PreferredEffect = unchecked((short)RegisterClipboardFormatW("Preferred DropEffect"));

	private Task? _preparing;

	private bool _async = true;

	private bool _running;

	/// <summary>Uživatel už pustil myš. Do té doby se cíl ptá jen na to, co by dostal.</summary>
	public bool Dropped { get; set; }

	/// <summary>Soubory nikdo nechtěl, například skončily v panelu Twinfile.</summary>
	public bool IsUnused => _preparing == null && !_running;

	public void GetData(ref FORMATETC format, out STGMEDIUM medium)
	{
		Marshal.ThrowExceptionForHR(QueryGetData(ref format));
		medium = new STGMEDIUM { tymed = TYMED.TYMED_HGLOBAL };
		if (format.cfFormat != FileDrop)
		{
			medium.unionmember = Global(BitConverter.GetBytes(1));
			return;
		}
		if (!Dropped)
		{
			medium.unionmember = Global(FileList(paths));
			return;
		}
		Wait(_preparing ??= prepare());
		List<string> ready = paths.Where(Path.Exists).ToList();
		if (ready.Count == 0)
		{
			throw new COMException(null, Cancelled);
		}
		medium.unionmember = Global(FileList(ready));
	}

	/// <summary>Volá se z vlákna oken, takže se během čekání musí dál zpracovávat jeho zprávy.</summary>
	private static void Wait(Task task)
	{
		if (!task.IsCompleted)
		{
			DispatcherFrame frame = new DispatcherFrame();
			task.ContinueWith(_ => Dispatcher.UIThread.Post(() => frame.Continue = false), TaskScheduler.Default);
			Dispatcher.UIThread.PushFrame(frame);
		}
		if (!task.IsCompletedSuccessfully)
		{
			throw new COMException(null, Cancelled);
		}
	}

	/// <summary>Struktura DROPFILES: hlavička a za ní cesty v UTF-16 ukončené nulou.</summary>
	private static byte[] FileList(IEnumerable<string> files)
	{
		const int header = 20;
		byte[] names = Encoding.Unicode.GetBytes(string.Concat(files.Select(f => f + "\0")) + "\0");
		byte[] data = new byte[header + names.Length];
		data[0] = header;
		data[16] = 1;
		names.CopyTo(data, header);
		return data;
	}

	private static nint Global(byte[] data)
	{
		// GMEM_FIXED, takže ukazatel je zároveň handle; uvolní ho příjemce.
		nint memory = Marshal.AllocHGlobal(data.Length);
		Marshal.Copy(data, 0, memory, data.Length);
		return memory;
	}

	public int QueryGetData(ref FORMATETC format)
	{
		return (format.cfFormat == FileDrop || format.cfFormat == PreferredEffect) && (format.tymed & TYMED.TYMED_HGLOBAL) != 0 ? 0 : BadFormat;
	}

	public IEnumFORMATETC EnumFormatEtc(DATADIR direction)
	{
		if (direction != DATADIR.DATADIR_GET)
		{
			throw new COMException(null, NotImplemented);
		}
		FORMATETC[] formats = new[] { FileDrop, PreferredEffect }.Select(f => new FORMATETC
		{
			cfFormat = f,
			dwAspect = DVASPECT.DVASPECT_CONTENT,
			lindex = -1,
			tymed = TYMED.TYMED_HGLOBAL
		}).ToArray();
		Marshal.ThrowExceptionForHR(SHCreateStdEnumFmtEtc((uint)formats.Length, formats, out IEnumFORMATETC result));
		return result;
	}

	public void GetDataHere(ref FORMATETC format, ref STGMEDIUM medium) => throw new COMException(null, NotImplemented);

	public int GetCanonicalFormatEtc(ref FORMATETC formatIn, out FORMATETC formatOut)
	{
		formatOut = default;
		return NotImplemented;
	}

	public void SetData(ref FORMATETC formatIn, ref STGMEDIUM medium, bool release) => throw new COMException(null, NotImplemented);

	public int DAdvise(ref FORMATETC format, ADVF advf, IAdviseSink sink, out int connection)
	{
		connection = 0;
		return NoAdvise;
	}

	public void DUnadvise(int connection) => throw new COMException(null, NoAdvise);

	public int EnumDAdvise(out IEnumSTATDATA? enumAdvise)
	{
		enumAdvise = null;
		return NoAdvise;
	}

	public void SetAsyncMode(bool enabled) => _async = enabled;

	public void GetAsyncMode(out bool enabled) => enabled = _async;

	public void StartOperation(IBindCtx? reserved) => _running = true;

	public void InOperation(out bool running) => running = _running;

	public void EndOperation(int result, IBindCtx? reserved, uint effects) => _running = false;

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	private static extern uint RegisterClipboardFormatW(string name);

	[DllImport("shell32.dll")]
	private static extern int SHCreateStdEnumFmtEtc(uint count, [MarshalAs(UnmanagedType.LPArray)] FORMATETC[] formats, out IEnumFORMATETC result);
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Twinfile.App.Services;

/// <summary>Obrázek položky, řádky shora dolů po čtyřech bajtech BGRA.</summary>
public sealed record ShellMenuIcon(byte[] Pixels, int Width, int Height)
{
	public Bitmap ToBitmap()
	{
		// Starší programy průhlednost nevyplňují, celý obrázek by pak zmizel.
		bool hasAlpha = Enumerable.Range(0, Pixels.Length / 4).Any(i => Pixels[i * 4 + 3] != 0);
		GCHandle pinned = GCHandle.Alloc(Pixels, GCHandleType.Pinned);
		try
		{
			return new Bitmap(PixelFormat.Bgra8888, hasAlpha ? AlphaFormat.Premul : AlphaFormat.Opaque, pinned.AddrOfPinnedObject(), new PixelSize(Width, Height), new Vector(96.0, 96.0), Width * 4);
		}
		finally
		{
			pinned.Free();
		}
	}
}

/// <summary>Položka menu Windows přečtená do obyčejných dat, menu samo už v tu chvíli neexistuje.</summary>
/// <param name="Text">Popisek i s „&amp;“ před písmenem zkratky, prázdný u oddělovače.</param>
/// <param name="Verb">Název příkazu, pokud ho položka prozradila. Zjišťuje se jen v první úrovni.</param>
public sealed record ShellMenuItem(string Text, string Verb, bool IsEnabled, bool IsChecked, ShellMenuIcon? Icon, IReadOnlyList<ShellMenuItem> Children)
{
	/// <summary>Příkazy, které má nabídka Twinfile vlastní. „twinfile“ do Windows zapisuje náhrada Průzkumníka.</summary>
	private static readonly HashSet<string> Own = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
	{
		"open", "runas", "cut", "copy", "paste", "delete", "rename", "properties", "copyaspath", "twinfile"
	};

	public bool IsSeparator => Text == "";

	/// <summary>Popisek pro Avalonii, která písmeno zkratky značí podtržítkem.</summary>
	public string Header
	{
		get
		{
			string text = Text.Split('\t')[0].Replace("_", "__").Replace("&&", "\0");
			int key = text.IndexOf('&');
			if (key >= 0)
			{
				text = text[..key] + "_" + text[(key + 1)..].Replace("&", "");
			}
			return text.Replace('\0', '&');
		}
	}

	/// <summary>Bez toho, co Twinfile umí sám, a bez oddělovačů, které by po tom zbyly na kraji nebo vedle sebe.</summary>
	public static IReadOnlyList<ShellMenuItem> WithoutOwn(IEnumerable<ShellMenuItem> items)
	{
		List<ShellMenuItem> result = new List<ShellMenuItem>();
		foreach (ShellMenuItem item in items.Where(i => !Own.Contains(i.Verb)))
		{
			if (!item.IsSeparator || result is [.., { IsSeparator: false }])
			{
				result.Add(item);
			}
		}
		if (result is [.., { IsSeparator: true }])
		{
			result.RemoveAt(result.Count - 1);
		}
		return result;
	}
}

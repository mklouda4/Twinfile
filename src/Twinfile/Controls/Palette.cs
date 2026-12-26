using Avalonia.Media;
using Twinfile.App.Services;

namespace Twinfile.App.Controls;

public sealed record Palette(IBrush Back, IBrush Alternate, IBrush Ink, IBrush Muted, IBrush Line, IBrush Selection, IBrush Cursor, IBrush Marked, IBrush Folder, IBrush Added, IBrush Changed, IBrush Removed, IBrush AddedBack, IBrush ChangedBack, IBrush RemovedBack)
{
	public static Palette Current => _current ?? (_current = From(ColorTheme.Current));

	private static Palette? _current;

	private static IBrush B(string c)
	{
		return new SolidColorBrush(Color.Parse(c)).ToImmutable();
	}

	public static Palette ForTerminal()
	{
		TerminalScheme current = TerminalScheme.Current;
		if ((object)current == null)
		{
			return Current;
		}
		Color color = Color.Parse(current.Back);
		Color color2 = Color.Parse(current.Ink);
		Color ink = color2;
		Color back = color;
		bool flag = (double)(int)back.R * 0.3 + (double)(int)back.G * 0.59 + (double)(int)back.B * 0.11 < 128.0;
		return Current with
		{
			Back = B(current.Back),
			Alternate = Between(0.05),
			Ink = B(current.Ink),
			Muted = Between(0.6),
			Line = Between(0.25),
			Selection = Between(0.28),
			Cursor = B(flag ? "#5CC8E8" : "#0B5C8A"),
			Removed = B(flag ? "#FF8A7E" : "#B3261E")
		};
		IBrush Between(double part)
		{
			return new SolidColorBrush(TerminalScheme.Mix(back, ink, part)).ToImmutable();
		}
	}

	static Palette()
	{
		ColorTheme.Changed += () =>
		{
			_current = null;
		};
	}

	private static Palette From(ColorTheme t)
	{
		return new Palette(B(t.Back), B(t.Alternate), B(t.Ink), B(t.Muted), B(t.Line), B(t.Selection), B(t.Accent), B(t.Marked), B(t.Folder), B(t.IsDark ? "#7BD296" : "#1D7A3E"), B(t.IsDark ? "#F0BE62" : "#9A6200"), B(t.IsDark ? "#FF9C92" : "#B3261E"), B(t.IsDark ? "#3040C060" : "#2630B050"), B(t.IsDark ? "#38F0B030" : "#38F0B030"), B(t.IsDark ? "#38FF6050" : "#28E04030"));
	}
}

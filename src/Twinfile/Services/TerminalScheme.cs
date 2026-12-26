using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;
using Twinfile.Core.Localization;

namespace Twinfile.App.Services;

public sealed record TerminalScheme(string Id, string Name, string Back, string Ink)
{
	public static TerminalScheme? Current { get; private set; }

	public const string FollowTheme = "Theme";

	public const string Custom = "Custom";

	public static readonly IReadOnlyList<TerminalScheme> All = new TerminalScheme[7]
	{
		new TerminalScheme("Theme", L.N("Podle motivu"), "", ""),
		new TerminalScheme("Cmd", L.N("Černé (cmd)"), "#0C0C0C", "#CCCCCC"),
		new TerminalScheme("PowerShell", L.N("Modré (PowerShell)"), "#012456", "#EEEDF0"),
		new TerminalScheme("Green", L.N("Zelené písmo"), "#0A0F0A", "#4AF26A"),
		new TerminalScheme("Amber", L.N("Jantarové písmo"), "#14100A", "#FFB642"),
		new TerminalScheme("Paper", L.N("Světlé"), "#FAFAFA", "#24292F"),
		new TerminalScheme("Custom", L.N("Vlastní barvy"), "", "")
	};

	public static event Action? Changed;

	public static TerminalScheme? Resolve(string id, string customBack, string customInk)
	{
		string text = id;
		if (!(text == "Theme"))
		{
			if (text == "Custom")
			{
				Color color;
				return (Color.TryParse(customBack, out color) && Color.TryParse(customInk, out color)) ? new TerminalScheme("Custom", "", customBack, customInk) : null;
			}
			return All.FirstOrDefault((TerminalScheme s) => s.Id == id);
		}
		return null;
	}

	public static void Apply(Settings s)
	{
		Current = Resolve(s.TerminalScheme, s.TerminalBack, s.TerminalInk);
		Changed?.Invoke();
	}

	public static Color Mix(Color a, Color b, double part)
	{
		return Color.FromRgb((byte)((double)(int)a.R + (double)(b.R - a.R) * part), (byte)((double)(int)a.G + (double)(b.G - a.G) * part), (byte)((double)(int)a.B + (double)(b.B - a.B) * part));
	}
}

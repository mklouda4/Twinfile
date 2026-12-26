using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Twinfile.Core.Localization;

namespace Twinfile.App.Services;

public sealed record ColorTheme(string Id, string Name, bool IsDark, string Chrome, string Back, string Alternate, string Line, string Ink, string Muted, string Accent, string Selection, string Marked, string Folder)
{
	public static readonly IReadOnlyList<ColorTheme> All = new ColorTheme[6]
	{
		new ColorTheme("Light", L.N("Světlý"), IsDark: false, "#EEF1F4", "#FFFFFF", "#F7F9FA", "#D5DAE0", "#1B2128", "#5B6672", "#0B6E75", "#CDE8EA", "#B3261E", "#D99A1C"),
		new ColorTheme("Sand", L.N("Písek"), IsDark: false, "#EFE8DA", "#FBF7EE", "#F5EFE1", "#D8CDB6", "#33291A", "#6E6049", "#9A4F14", "#F0DDBB", "#A3231B", "#B9822B"),
		new ColorTheme("Dark", L.N("Tmavý"), IsDark: true, "#20252B", "#171B20", "#1B2026", "#343B44", "#E4E8EC", "#98A4B0", "#4FBAC2", "#1F4A4F", "#FF9C92", "#E8B64C"),
		new ColorTheme("Night", L.N("Půlnoc"), IsDark: true, "#161B2E", "#0F1322", "#141930", "#2C3454", "#DFE4F7", "#93A0C8", "#8FA8FF", "#2A3767", "#FFB27A", "#C9A8FF"),
		new ColorTheme("Contrast", L.N("Vysoký kontrast"), IsDark: true, "#000000", "#000000", "#0C0C0C", "#7A7A7A", "#FFFFFF", "#D0D0D0", "#FFD900", "#4A3F00", "#FFD900", "#FFFFFF"),
		new ColorTheme("Classic", L.N("Modrý Commander"), IsDark: true, "#00005F", "#0000A0", "#0000A8", "#3C7CC8", "#C8F4F8", "#8CC8E8", "#58F0F0", "#006C8C", "#FFFF60", "#FFFFFF")
	};

	// Musí zůstat až za All: statické inicializátory běží v pořadí zápisu.
	public static ColorTheme Current { get; private set; } = All[0];

	public static event Action? Changed;

	public static ColorTheme Resolve(string id)
	{
		return All.FirstOrDefault((ColorTheme t) => t.Id == id) ?? All.First((ColorTheme t) =>
		{
			string id2 = t.Id;
			Application? current = Application.Current;
			return id2 == ((current != null && current.PlatformSettings?.GetColorValues().ThemeVariant == PlatformThemeVariant.Dark) ? "Dark" : "Light");
		});
	}

	public static void Apply(string id)
	{
		Application app = Application.Current;
		ColorTheme colorTheme = (Current = Resolve(id));
		app.RequestedThemeVariant = (colorTheme.IsDark ? ThemeVariant.Dark : ThemeVariant.Light);
		Set("Chrome", colorTheme.Chrome);
		Set("Surface", colorTheme.Back);
		Set("Line", colorTheme.Line);
		Set("Ink", colorTheme.Ink);
		Set("Muted", colorTheme.Muted);
		Set("Accent", colorTheme.Accent);
		Color color = Color.Parse(colorTheme.Accent);
		if (colorTheme.IsDark)
		{
			color = Color.FromRgb((byte)((double)(int)color.R * 0.55), (byte)((double)(int)color.G * 0.55), (byte)((double)(int)color.B * 0.55));
		}
		string[] array = new string[7] { "SystemAccentColor", "SystemAccentColorDark1", "SystemAccentColorDark2", "SystemAccentColorDark3", "SystemAccentColorLight1", "SystemAccentColorLight2", "SystemAccentColorLight3" };
		foreach (string key in array)
		{
			app.Resources[key] = color;
		}
		Changed?.Invoke();
		void Set(string key2, string s)
		{
			app.Resources[key2] = new SolidColorBrush(Color.Parse(s));
		}
	}
}

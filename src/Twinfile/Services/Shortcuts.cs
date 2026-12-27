using System.Collections.Generic;
using System.Linq;
using Avalonia.Input;
using Twinfile.Core.Localization;

namespace Twinfile.App.Services;

public sealed class Shortcuts(Settings settings)
{
	public static readonly IReadOnlyList<CommandInfo> All = new CommandInfo[]
	{
		new CommandInfo("rename", ShortcutScope.Main, L.N("Přejmenovat"), "F2"),
		new CommandInfo("view", ShortcutScope.Main, L.N("Zobrazit"), "F3"),
		new CommandInfo("edit", ShortcutScope.Main, L.N("Upravit"), "F4"),
		new CommandInfo("copy", ShortcutScope.Main, L.N("Kopírovat"), "F5"),
		new CommandInfo("move", ShortcutScope.Main, L.N("Přesunout"), "F6"),
		new CommandInfo("newFolder", ShortcutScope.Main, L.N("Nová složka"), "F7"),
		new CommandInfo("delete", ShortcutScope.Main, L.N("Smazat"), "F8"),
		new CommandInfo("properties", ShortcutScope.Main, L.N("Vlastnosti"), "Alt+Enter"),
		new CommandInfo("filter", ShortcutScope.Main, L.N("Filtrovat seznam"), "Ctrl+S"),
		new CommandInfo("search", ShortcutScope.Main, L.N("Hledat soubory"), "Alt+F7"),
		new CommandInfo("compareFolders", ShortcutScope.Main, L.N("Porovnat složky"), "Ctrl+D"),
		new CommandInfo("compareFiles", ShortcutScope.Main, L.N("Porovnat soubory"), "Ctrl+Shift+D"),
		new CommandInfo("pack", ShortcutScope.Main, L.N("Sbalit do ZIP"), "Alt+F5"),
		new CommandInfo("connect", ShortcutScope.Main, L.N("Připojit server"), "Ctrl+N"),
		new CommandInfo("disconnect", ShortcutScope.Main, L.N("Odpojit server a zavřít jeho záložky"), "Ctrl+Shift+F"),
		new CommandInfo("placesLeft", ShortcutScope.Main, L.N("Disky vlevo"), "Alt+F1"),
		new CommandInfo("placesRight", ShortcutScope.Main, L.N("Disky vpravo"), "Alt+F2"),
		new CommandInfo("back", ShortcutScope.Main, L.N("Zpět"), "Alt+Left"),
		new CommandInfo("forward", ShortcutScope.Main, L.N("Vpřed"), "Alt+Right"),
		new CommandInfo("up", ShortcutScope.Main, L.N("O složku výš"), "Alt+Up"),
		new CommandInfo("address", ShortcutScope.Main, L.N("Napsat cestu"), "Alt+D"),
		new CommandInfo("newTab", ShortcutScope.Main, L.N("Nová záložka"), "Ctrl+T"),
		new CommandInfo("closeTab", ShortcutScope.Main, L.N("Zavřít záložku"), "Ctrl+W"),
		new CommandInfo("nextTab", ShortcutScope.Main, L.N("Další záložka"), "Ctrl+Tab"),
		new CommandInfo("previousTab", ShortcutScope.Main, L.N("Předchozí záložka"), "Ctrl+Shift+Tab"),
		new CommandInfo("swap", ShortcutScope.Main, L.N("Prohodit panely"), "Ctrl+U"),
		new CommandInfo("refresh", ShortcutScope.Main, L.N("Obnovit"), "Ctrl+R"),
		new CommandInfo("hidden", ShortcutScope.Main, L.N("Zobrazit skryté soubory"), "Ctrl+H"),
		new CommandInfo("sidebar", ShortcutScope.Main, L.N("Boční panel"), "Ctrl+B"),
		new CommandInfo("layout", ShortcutScope.Main, L.N("Přepnout rozložení"), "Ctrl+L"),
		new CommandInfo("commandLine", ShortcutScope.Main, L.N("Příkazová řádka"), "Ctrl+G"),
		new CommandInfo("insertName", ShortcutScope.Main, L.N("Vložit jméno do příkazové řádky"), "Ctrl+Enter"),
		new CommandInfo("git", ShortcutScope.Main, L.N("Git"), "Ctrl+Shift+G"),
		new CommandInfo("terminal", ShortcutScope.Main, L.N("Terminál"), "F9"),
		new CommandInfo("terminalWindow", ShortcutScope.Main, L.N("Terminál v samostatném okně"), "Shift+F9"),
		new CommandInfo("scripts", ShortcutScope.Main, L.N("Skripty"), "Ctrl+Shift+S"),
		new CommandInfo("settings", ShortcutScope.Main, L.N("Nastavení"), "Ctrl+OemComma"),
		new CommandInfo("toRight", ShortcutScope.Compare, L.N("Kopírovat doprava"), "Right"),
		new CommandInfo("toLeft", ShortcutScope.Compare, L.N("Kopírovat doleva"), "Left"),
		new CommandInfo("skip", ShortcutScope.Compare, L.N("Nic nedělat"), "Space"),
		new CommandInfo("deleteLeft", ShortcutScope.Compare, L.N("Smazat vlevo"), ""),
		new CommandInfo("deleteRight", ShortcutScope.Compare, L.N("Smazat vpravo"), ""),
		new CommandInfo("diff", ShortcutScope.Compare, L.N("Porovnat obsah"), "Enter"),
		new CommandInfo("run", ShortcutScope.Compare, L.N("Provést"), "Ctrl+Enter"),
		new CommandInfo("again", ShortcutScope.Compare, L.N("Porovnat znovu"), "F5"),
		new CommandInfo("byContent", ShortcutScope.Compare, L.N("Podle obsahu"), "Ctrl+O"),
		new CommandInfo("ignoreTime", ShortcutScope.Compare, L.N("Ignorovat datum"), "Ctrl+D"),
		new CommandInfo("showSame", ShortcutScope.Compare, L.N("Ukázat stejné"), "Ctrl+D1"),
		new CommandInfo("showDifferent", ShortcutScope.Compare, L.N("Ukázat rozdílné"), "Ctrl+D2"),
		new CommandInfo("showSingle", ShortcutScope.Compare, L.N("Ukázat jen na jedné straně"), "Ctrl+D3"),
		new CommandInfo("nextDifference", ShortcutScope.Diff, L.N("Další rozdíl"), "F3"),
		new CommandInfo("previousDifference", ShortcutScope.Diff, L.N("Předchozí rozdíl"), "Shift+F3")
	};

	private static readonly HashSet<string> Reserved = new HashSet<string>
	{
		"Enter", "Tab", "Escape", "Back", "Space", "Insert", "Delete", "Shift+Delete", "Up", "Down",
		"Home", "End", "PageUp", "PageDown", "Shift+Up", "Shift+Down", "Shift+Home", "Shift+End", "Shift+PageUp", "Shift+PageDown",
		"Ctrl+A", "Ctrl+C", "Ctrl+X", "Ctrl+V", "Ctrl+Space"
	};

	private static readonly HashSet<string> ReservedInCompare = new HashSet<string> { "Escape", "Tab", "Up", "Down", "Home", "End", "PageUp", "PageDown", "Ctrl+A" };

	public string Get(string id)
	{
		return settings.Shortcuts.GetValueOrDefault(id) ?? All.First((CommandInfo c) => c.Id == id).Default;
	}

	public string? Find(ShortcutScope scope, Key key, KeyModifiers mods)
	{
		string pressed = Format(key, mods);
		return All.FirstOrDefault((CommandInfo c) => c.Scope == scope && Get(c.Id) == pressed)?.Id;
	}

	public string Tip(string id)
	{
		string name = L.T(All.First((CommandInfo c) => c.Id == id).Name);
		string keys = Get(id);
		return keys == "" ? name : name + " (" + Display(keys) + ")";
	}

	public static string Format(Key key, KeyModifiers mods)
	{
		string text = key switch
		{
			Key.Return => "Enter", 
			Key.PageUp => "PageUp", 
			Key.PageDown => "PageDown", 
			_ => key.ToString(), 
		};
		return (mods.HasFlag(KeyModifiers.Control) ? "Ctrl+" : "") + (mods.HasFlag(KeyModifiers.Alt) ? "Alt+" : "") + (mods.HasFlag(KeyModifiers.Shift) ? "Shift+" : "") + (mods.HasFlag(KeyModifiers.Meta) ? "Meta+" : "") + text;
	}

	public static string Display(string keys)
	{
		(string modifiers, string key) = Split(keys);
		return modifiers + key switch
		{
			"OemComma" => ",",
			"OemPeriod" => ".",
			"OemMinus" => "-",
			"OemPlus" => "+",
			"Left" => "←",
			"Right" => "→",
			"Up" => "↑",
			"Down" => "↓",
			"Back" => "Backspace",
			"Space" => L.T("Mezerník"),
			['D', var digit] when char.IsDigit(digit) => digit.ToString(),
			['N', 'u', 'm', 'P', 'a', 'd', .. var rest] => "Num " + rest,
			_ => key
		};
	}

	/// <summary>Rozdělí zápis zkratky na část s Ctrl, Alt a podobně (i s posledním plusem) a na klávesu.</summary>
	private static (string Modifiers, string Key) Split(string keys)
	{
		int start = keys.LastIndexOf('+') + 1;
		return (keys[..start], keys[start..]);
	}

	public static string? Problem(ShortcutScope scope, string keys)
	{
		if (((scope == ShortcutScope.Main) ? Reserved : ReservedInCompare).Contains(keys))
		{
			return L.F($"{Display(keys)} má v seznamu pevný význam.");
		}
		bool bare = !keys.Contains("Ctrl+") && !keys.Contains("Alt+") && !keys.Contains("Meta+");
		bool isFunctionKey = Split(keys).Key is ['F', >= '0' and <= '9'] or ['F', >= '0' and <= '9', _];
		if (scope == ShortcutScope.Main && bare && !isFunctionKey)
		{
			return L.T("V hlavním okně přidej Ctrl nebo Alt, samotná klávesa hledá v seznamu.");
		}
		return null;
	}
}

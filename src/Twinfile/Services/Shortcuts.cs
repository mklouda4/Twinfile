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
		string text = Format(key, mods);
		return All.FirstOrDefault((CommandInfo c) => c.Scope == scope && Get(c.Id) == text)?.Id;
	}

	public string Tip(string id)
	{
		string text = L.T(All.First((CommandInfo c) => c.Id == id).Name);
		string text2 = Get(id);
		if (text2 == null || text2.Length <= 0)
		{
			return text;
		}
		return text + " (" + Display(text2) + ")";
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
		int num = keys.LastIndexOf('+') + 1;
		int num2 = num;
		string text = keys.Substring(num2, keys.Length - num2);
		string text2;
		switch (text)
		{
		default:
		{
			int length = text.Length;
			if (length < 6)
			{
				if (length == 2 && text[0] == 'D')
				{
					char c = text[1];
					if (char.IsDigit(c))
					{
						text2 = c.ToString();
						break;
					}
				}
			}
			else if (text[0] == 'N')
			{
				char c = text[1];
				if (c == 'u' && text[2] == 'm' && text[3] == 'P' && text[4] == 'a' && text[5] == 'd')
				{
					string text3 = text.Substring(6, length - 6);
					text2 = "Num " + text3;
					break;
				}
			}
			goto case null;
		}
		case "OemComma":
			text2 = ",";
			break;
		case "OemPeriod":
			text2 = ".";
			break;
		case "OemMinus":
			text2 = "-";
			break;
		case "OemPlus":
			text2 = "+";
			break;
		case "Left":
			text2 = "←";
			break;
		case "Right":
			text2 = "→";
			break;
		case "Up":
			text2 = "↑";
			break;
		case "Down":
			text2 = "↓";
			break;
		case "Back":
			text2 = "Backspace";
			break;
		case "Space":
			text2 = L.T("Mezerník");
			break;
		case null:
			text2 = text;
			break;
		}
		string text4 = text2;
		return keys.Substring(0, num) + text4;
	}

	public static string? Problem(ShortcutScope scope, string keys)
	{
		if (((scope == ShortcutScope.Main) ? Reserved : ReservedInCompare).Contains(keys))
		{
			return L.F($"{Display(keys)} má v seznamu pevný význam.");
		}
		bool flag = !keys.Contains("Ctrl+") && !keys.Contains("Alt+") && !keys.Contains("Meta+");
		int num = keys.LastIndexOf('+') + 1;
		string text = keys.Substring(num, keys.Length - num);
		num = text.Length;
		bool flag2 = (uint)(num - 2) <= 1u;
		bool flag3 = flag2 && text[0] == 'F' && char.IsDigit(text[1]);
		if (((scope == ShortcutScope.Main) & flag) && !flag3)
		{
			return L.T("V hlavním okně přidej Ctrl nebo Alt, samotná klávesa hledá v seznamu.");
		}
		return null;
	}
}

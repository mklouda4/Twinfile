using System;
using System.Collections;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Localization;
using Twinfile.Core.Operations;

namespace Twinfile.App.Views;

/// <summary>Nabídka vlastních skriptů a jejich spuštění v otevřené složce.</summary>
public partial class MainWindow
{
	/// <summary>U příkazové řádky se nabídka otevře nad tlačítkem, bez ní uprostřed panelu.</summary>
	private void ShowScriptsMenu(PanelView panel)
	{
		bool atButton = CommandBar.IsInputVisible;
		MenuFlyout menu = new MenuFlyout { Placement = atButton ? PlacementMode.TopEdgeAlignedRight : PlacementMode.Center };
		FillScripts(menu.Items, panel);
		menu.ShowAt(atButton ? CommandBar.ScriptsButton : panel.List);
	}

	private void FillScripts(IList menu, PanelView panel)
	{
		IReadOnlyList<Script> scripts = _state.Scripts.All();
		AddSection(menu, "");
		if (scripts.Count > 0)
		{
			menu.Add(new Separator());
		}
		menu.Add(Item(scripts.Count == 0 ? L.T("Přidat skript…") : L.T("Upravit skripty…"), () => new ScriptsWindow(_state.Scripts).ShowDialog(this)));
		menu.Add(Item(L.T("Otevřít složku skriptů"), () =>
		{
			Directory.CreateDirectory(_state.Scripts.Folder);
			return panel.Vm.ShowAsync(_state.Scripts.Folder);
		}));

		void AddSection(IList parent, string section)
		{
			string prefix = section == "" ? "" : section + "/";
			foreach (string name in scripts.Where(s => s.Section.StartsWith(prefix, StringComparison.Ordinal) && s.Section.Length > prefix.Length)
				.Select(s => s.Section[prefix.Length..].Split('/')[0]).Distinct())
			{
				MenuItem item = new MenuItem { Header = name.Replace("_", "__") };
				AddSection(item.Items, prefix + name);
				parent.Add(item);
			}
			List<IGrouping<ShellKind, Script>> kinds = scripts.Where(s => s.Section == section).GroupBy(s => s.Kind).ToList();
			foreach (IGrouping<ShellKind, Script> kind in kinds)
			{
				if (parent.Count > 0)
				{
					parent.Add(new Separator());
				}
				parent.Add(new MenuItem { Header = ScriptsWindow.ShortName(kind.Key), IsEnabled = false });
				foreach (Script script in kind)
				{
					MenuItem item = Item(script.Name, () => RunScriptAsync(panel, script));
					item.IsEnabled = panel.Vm.Tab.FileSystem is LocalFileSystem;
					parent.Add(item);
				}
			}
		}

		MenuItem Item(string text, Func<Task> action)
		{
			MenuItem item = new MenuItem { Header = text.Replace("_", "__") };
			item.Click += async (_, _) =>
			{
				panel.List.Focus();
				await GuardAsync(action);
			};
			return item;
		}
	}

	private async Task RunScriptAsync(PanelView panel, Script script)
	{
		string directory = panel.Vm.Tab.Location.Path;
		string[] files = panel.Vm.Tab.Targets.Select(t => t.Path).ToArray();
		CommandBar.IsVisible = true;
		await CommandBar.RunScriptAsync(script, files, directory);
	}

	/// <summary>Výstup skriptu je vidět i s vypnutou příkazovou řádkou.</summary>
	private void ShowCommandBar()
	{
		CommandBar.IsInputVisible = _state.Settings.ShowCommandLine;
		CommandBar.IsVisible = CommandBar.IsInputVisible || CommandBar.IsOutputVisible || CommandBar.IsRunning;
	}
}

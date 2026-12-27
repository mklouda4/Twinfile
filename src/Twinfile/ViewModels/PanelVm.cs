using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Twinfile.App.Services;
using Twinfile.Core.FileSystems;

namespace Twinfile.App.ViewModels;

public sealed partial class PanelVm(AppState state) : ObservableObject
{
	public ObservableCollection<TabVm> Tabs { get; } = new ObservableCollection<TabVm>();

	/// <summary>Otevřená záložka. Prázdná je jen do chvíle, než <see cref="RestoreAsync"/> založí první.</summary>
	[ObservableProperty]
	public partial TabVm Tab { get; set; } = null!;

	partial void OnTabChanged(TabVm oldValue, TabVm newValue)
	{
		// První záložka žádnou předchozí nemá.
		oldValue?.IsShown = false;
		newValue.IsShown = true;
	}

	[ObservableProperty]
	public partial bool IsActive { get; set; }

	public AppState State => state;

	public event Action<TabVm>? TabClosed;

	private static Place Home => new Place(new Location(LocalFileSystem.Instance, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));

	public List<string> SavedPaths => (from p in Tabs.Select((TabVm t) => t.Place).Select((Place p) =>
		{
			while (true)
			{
				Place? owner = p.Owner;
				if (owner is null)
				{
					break;
				}
				p = owner;
			}
			return p;
		})
		where p.Location.FileSystem is LocalFileSystem
		select p.Location.Path).ToList();

	public async Task RestoreAsync(IEnumerable<string> paths)
	{
		foreach (string path in paths.Where(Directory.Exists))
		{
			await AddTabAsync(new Place(new Location(LocalFileSystem.Instance, path)));
		}
		if (Tabs.Count == 0)
		{
			await AddTabAsync(Home);
		}
		Tab = Tabs[0];
	}

	public async Task AddTabAsync(Place place)
	{
		TabVm tab = new TabVm(state, place);
		Tabs.Add(tab);
		Tab = tab;
		await tab.ReloadAsync();
	}

	/// <summary>Přepne na záložku s danou složkou, nebo ji otevře v nové.</summary>
	public async Task ShowAsync(string path)
	{
		StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
		string wanted = Path.TrimEndingDirectorySeparator(path);
		TabVm? open = Tabs.FirstOrDefault((TabVm t) => t.FileSystem is LocalFileSystem && Path.TrimEndingDirectorySeparator(t.Location.Path).Equals(wanted, comparison));
		if (open != null)
		{
			Tab = open;
			await open.ReloadAsync();
			return;
		}
		await AddTabAsync(new Place(new Location(LocalFileSystem.Instance, path)));
	}

	public void CloseTab(TabVm tab)
	{
		// Panel bez záložky být nemůže, místo serveru se proto ukáže domovská složka.
		if (Tabs.Count == 1 && tab.IsOnServer)
		{
			_ = AddTabAsync(Home);
		}
		if (Tabs.Count != 1)
		{
			int index = Tabs.IndexOf(tab);
			if (Tab == tab)
			{
				Tab = Tabs[(index == Tabs.Count - 1) ? (index - 1) : (index + 1)];
			}
			Tabs.Remove(tab);
			tab.Dispose();
			TabClosed?.Invoke(tab);
		}
	}

	public void CloseServer(IFileSystem server)
	{
		foreach (TabVm tab in Tabs.Where((TabVm t) => t.Place.Server == server).ToList())
		{
			CloseTab(tab);
		}
		foreach (TabVm tab in Tabs)
		{
			tab.Forget(server);
		}
	}

	public void CycleTab(int step)
	{
		Tab = Tabs[(Tabs.IndexOf(Tab) + step + Tabs.Count) % Tabs.Count];
	}
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Twinfile.App.ViewModels;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Git;
using Twinfile.Core.Localization;
using Twinfile.Core.Operations;

namespace Twinfile.App.Views;

/// <summary>Nabídka Gitu nad větví ve stavovém řádku panelu.</summary>
public partial class MainWindow
{
	private async Task ShowGitMenuAsync(PanelView panel)
	{
		if (panel.Vm.Tab?.Git is not { } git)
		{
			throw new NotSupportedException(L.T("Tahle složka není v repozitáři Gitu."));
		}
		string root = git.Root;
		IReadOnlyList<GitBranch> branches = await Task.Run(() => GitClient.BranchesAsync(root));
		bool hasStash = await Task.Run(() => GitClient.HasStashAsync(root));

		MenuItem switchTo = new MenuItem { Header = L.T("Přepnout větev"), IsEnabled = branches.Any(b => !b.Current) };
		foreach (GitBranch branch in branches)
		{
			MenuItem item = Item(branch.Name, () => GitJobAsync(panel, root, L.F($"Přepínám na {branch.Name}"), ct => GitClient.SwitchAsync(root, branch, ct)));
			item.ToggleType = MenuItemToggleType.Radio;
			item.IsChecked = branch.Current;
			item.IsEnabled = !branch.Current;
			switchTo.Items.Add(item);
		}
		MenuItem pop = Item(L.T("Vrátit odložené změny"), () => GitJobAsync(panel, root, L.T("Vracím odložené změny"), ct => GitClient.StashPopAsync(root, ct)));
		pop.IsEnabled = hasStash;
		MenuItem stash = Item(L.T("Odložit změny"), () => GitJobAsync(panel, root, L.T("Odkládám změny"), ct => GitClient.StashAsync(root, ct)));
		stash.IsEnabled = git.ChangedCount > 0;

		MenuFlyout menu = new MenuFlyout { Placement = PlacementMode.TopEdgeAlignedRight };
		menu.Items.Add(Item(L.T("Změny a commit…"), () => OpenGitWindow(panel, root)));
		menu.Items.Add(new Separator());
		menu.Items.Add(switchTo);
		menu.Items.Add(Item(L.T("Nová větev…"), () => NewBranchAsync(panel, root)));
		menu.Items.Add(new Separator());
		menu.Items.Add(Item(L.T("Zjistit novinky (fetch)"), () => GitJobAsync(panel, root, L.T("Zjišťuji novinky na serveru"), ct => GitClient.FetchAsync(root, ct))));
		menu.Items.Add(Item(Counted(L.T("Stáhnout (pull)"), git.Behind), () => GitJobAsync(panel, root, L.T("Stahuji ze serveru"), ct => GitClient.PullAsync(root, ct))));
		menu.Items.Add(Item(Counted(L.T("Odeslat (push)"), git.Ahead), () => PushAsync(panel, root)));
		menu.Items.Add(new Separator());
		menu.Items.Add(stash);
		menu.Items.Add(pop);
		menu.ShowAt(panel.GitAnchor);

		static string Counted(string text, int count) => count > 0 ? $"{text}  {count}" : text;

		MenuItem Item(string text, Func<Task> action)
		{
			MenuItem item = new MenuItem { Header = text.Replace("_", "__") };
			item.Click += async (object? _, RoutedEventArgs _) =>
			{
				panel.List.Focus();
				await GuardAsync(action);
			};
			return item;
		}
	}

	private async Task NewBranchAsync(PanelView panel, string root)
	{
		string? name = await Dialogs.PromptAsync(this, L.T("Nová větev"), L.T("Jméno větve"), "", L.T("Vytvořit"));
		if (!string.IsNullOrWhiteSpace(name))
		{
			await GitJobAsync(panel, root, L.T("Zakládám větev"), ct => GitClient.CreateBranchAsync(root, name.Trim(), ct));
		}
	}

	private Task PushAsync(PanelView panel, string root)
	{
		return GitJobAsync(panel, root, L.T("Odesílám na server"), ct => GitClient.PushAsync(root, ct));
	}

	private Task OpenGitWindow(PanelView panel, string root)
	{
		GitWindow window = new GitWindow(_state, root);
		window.Committed += async (bool push) =>
		{
			await GuardAsync(async () =>
			{
				await RefreshAsync();
				if (push)
				{
					await PushAsync(panel, root);
				}
			});
		};
		window.Show(this);
		return Task.CompletedTask;
	}

	private async Task GitJobAsync(PanelView panel, string root, string title, Func<CancellationToken, Task> work)
	{
		try
		{
			await _jobs.RunAsync(title, async job =>
			{
				await work(job.Token);
				return new OperationResult(1, 0, Array.Empty<OperationError>());
			});
		}
		finally
		{
			TabVm tab = panel.Vm.Tab;
			if (tab.FileSystem is LocalFileSystem && !Directory.Exists(tab.Location.Path) && Directory.Exists(root))
			{
				// Otevřená složka na druhé větvi není.
				await tab.GoAsync(new Twinfile.Core.FileSystems.Location(LocalFileSystem.Instance, root));
			}
			await RefreshAsync();
		}
	}
}

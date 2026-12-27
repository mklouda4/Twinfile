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

		bool merging = await Task.Run(() => GitClient.IsMergingAsync(root));
		bool rebasing = await Task.Run(() => GitClient.IsRebasingAsync(root));

		MenuItem switchTo = new MenuItem { Header = L.T("Přepnout větev"), IsEnabled = !rebasing && branches.Any(b => !b.Current) };
		foreach (GitBranch branch in branches)
		{
			MenuItem item = Item(branch.Name, () => GitJobAsync(panel, root, L.F($"Přepínám na {branch.Name}"), ct => GitClient.SwitchAsync(root, branch, ct)));
			item.ToggleType = MenuItemToggleType.Radio;
			item.IsChecked = branch.Current;
			item.IsEnabled = !branch.Current;
			switchTo.Items.Add(item);
		}
		MenuItem merge = new MenuItem { Header = L.T("Sloučit do aktuální větve"), IsEnabled = !merging && !rebasing && branches.Any(b => !b.Current) };
		MenuItem rebase = new MenuItem { Header = L.T("Rebase na větev"), IsEnabled = merge.IsEnabled };
		MenuItem delete = new MenuItem { Header = L.T("Smazat větev"), IsEnabled = branches.Any(b => !b.Current && !b.Remote) };
		foreach (GitBranch branch in branches.Where(b => !b.Current))
		{
			merge.Items.Add(Item(branch.Name, () => GitJobAsync(panel, root, L.F($"Slučuji {branch.Name}"), ct => GitClient.MergeAsync(root, branch, ct))));
			rebase.Items.Add(Item(branch.Name, () => RebaseAsync(panel, root, branch)));
			if (!branch.Remote)
			{
				delete.Items.Add(Item(branch.Name, () => DeleteBranchAsync(panel, root, branch)));
			}
		}
		MenuItem pop = Item(L.T("Vrátit odložené změny"), () => GitJobAsync(panel, root, L.T("Vracím odložené změny"), ct => GitClient.StashPopAsync(root, ct)));
		pop.IsEnabled = hasStash;
		MenuItem stash = Item(L.T("Odložit změny"), () => GitJobAsync(panel, root, L.T("Odkládám změny"), ct => GitClient.StashAsync(root, ct)));
		stash.IsEnabled = git.ChangedCount > 0;

		MenuFlyout menu = new MenuFlyout { Placement = PlacementMode.TopEdgeAlignedRight };
		menu.Items.Add(Item(L.T("Změny a commit…"), () => OpenGitWindow(panel, root)));
		menu.Items.Add(Item(L.T("Historie…"), () => OpenGitWindow(panel, root, history: true)));
		menu.Items.Add(new Separator());
		menu.Items.Add(switchTo);
		menu.Items.Add(Item(L.T("Nová větev…"), () => NewBranchAsync(panel, root)));
		menu.Items.Add(merge);
		menu.Items.Add(rebase);
		if (merging)
		{
			menu.Items.Add(Item(L.T("Zrušit slučování…"), () => AbortMergeAsync(panel, root)));
		}
		if (rebasing)
		{
			menu.Items.Add(Item(L.T("Pokračovat v rebase…"), () => ContinueRebaseAsync(panel, root)));
			menu.Items.Add(Item(L.T("Zrušit rebase…"), () => AbortRebaseAsync(panel, root)));
		}
		menu.Items.Add(delete);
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

	private async Task DeleteBranchAsync(PanelView panel, string root, GitBranch branch)
	{
		bool merged = await Task.Run(() => GitClient.IsMergedAsync(root, branch));
		string text = merged
			? L.F($"Smazat větev „{branch.Name}“? Její commity už jsou v aktuální větvi, takže se nic neztratí.")
			: L.F($"Smazat větev „{branch.Name}“? Má commity, které v aktuální větvi nejsou, a můžeš o ně přijít.");
		if (await Dialogs.ConfirmAsync(this, L.T("Smazat větev"), text, L.T("Smazat")))
		{
			await GitJobAsync(panel, root, L.F($"Mažu větev {branch.Name}"), ct => GitClient.DeleteBranchAsync(root, branch, ct));
		}
	}

	private async Task AbortMergeAsync(PanelView panel, string root)
	{
		if (await Dialogs.ConfirmAsync(this, L.T("Zrušit slučování"), L.T("Vrátit se do stavu před slučováním? Rozpracované řešení konfliktů se zahodí."), L.T("Zrušit slučování")))
		{
			await GitJobAsync(panel, root, L.T("Ruším slučování"), ct => GitClient.AbortMergeAsync(root, ct));
		}
	}

	private async Task RebaseAsync(PanelView panel, string root, GitBranch branch)
	{
		bool pushed = await Task.Run(() => GitClient.RebaseRewritesPushedAsync(root, branch));
		string text = L.F($"Přehrát commity aktuální větve nad „{branch.Name}“? Dostanou nová čísla.");
		if (pushed)
		{
			text += "\n" + L.T("Část z nich už je na serveru, takže po rebase neprojde obyčejné odeslání a ostatním se historie rozejde.");
		}
		if (await Dialogs.ConfirmAsync(this, L.T("Rebase"), text, L.T("Rebase")))
		{
			await GitJobAsync(panel, root, L.F($"Rebase na {branch.Name}"), ct => GitClient.RebaseAsync(root, branch, ct));
		}
	}

	private async Task ContinueRebaseAsync(PanelView panel, string root)
	{
		GitSnapshot? status = await Task.Run(() => GitClient.StatusAsync(root));
		string[] conflicts = status?.Changes.Where(c => c.State == GitState.Conflicted).Select(c => c.Path).ToArray() ?? Array.Empty<string>();
		if (conflicts.Length == 0 || await Dialogs.ConfirmAsync(this, L.T("Pokračovat v rebase"),
			L.T("Tyto soubory měly konflikt a použijí se tak, jak teď jsou:") + "\n" + string.Join("\n", conflicts.Take(10)) + (conflicts.Length > 10 ? "\n…" : ""), L.T("Pokračovat")))
		{
			await GitJobAsync(panel, root, L.T("Pokračuji v rebase"), ct => GitClient.ContinueRebaseAsync(root, ct));
		}
	}

	private async Task AbortRebaseAsync(PanelView panel, string root)
	{
		if (await Dialogs.ConfirmAsync(this, L.T("Zrušit rebase"), L.T("Vrátit větev do stavu před rebase? Rozpracované řešení konfliktů se zahodí."), L.T("Zrušit rebase")))
		{
			await GitJobAsync(panel, root, L.T("Ruším rebase"), ct => GitClient.AbortRebaseAsync(root, ct));
		}
	}

	private Task PushAsync(PanelView panel, string root)
	{
		return GitJobAsync(panel, root, L.T("Odesílám na server"), ct => GitClient.PushAsync(root, ct));
	}

	private Task OpenGitWindow(PanelView panel, string root, bool history = false)
	{
		GitWindow window = new GitWindow(_state, root, history);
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
		window.Discarded += async () => await GuardAsync(RefreshAsync);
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
			TabVm? tab = panel.Vm.Tab;
			if (tab.FileSystem is LocalFileSystem && !Directory.Exists(tab.Location.Path) && Directory.Exists(root))
			{
				// Otevřená složka na druhé větvi není.
				await tab.GoAsync(new Twinfile.Core.FileSystems.Location(LocalFileSystem.Instance, root));
			}
			await RefreshAsync();
		}
	}
}

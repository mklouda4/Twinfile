using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using Twinfile.App.Services;
using Twinfile.App.ViewModels;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Localization;
using Twinfile.Core.Operations;

namespace Twinfile.App.Views;

/// <summary>Terminál na serveru a úprava souborů, které nejsou na disku.</summary>
public partial class MainWindow
{
	private readonly List<RemoteEdit> _edits = new List<RemoteEdit>();

	private readonly DispatcherTimer _editTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };

	private bool _savingEdits;

	/// <summary>Zatímco se připojuje nebo odpojuje, nepoužité servery se nezavírají.</summary>
	private int _holdServers;

	private void StartRemoteEdits()
	{
		_editTimer.Tick += async (_, _) => await SaveEditsAsync(e => e.IsReadyToSave());
		_editTimer.Start();
	}

	private async Task OpenTerminalAsync(string? directory = null)
	{
		TabVm? tab = _active.Vm.Tab;
		directory ??= tab.Location.Path;
		switch (tab.FileSystem)
		{
		case LocalFileSystem:
			Terminals.Open(CommandBar.Kind, directory);
			break;
		case SftpFileSystem server:
			using (CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
			{
				SshShell shell = await Task.Run(() => server.OpenShellAsync(directory, timeout.Token));
				Terminals.Open(server, shell);
			}
			break;
		default:
			throw new NotSupportedException(L.T("Terminál jde otevřít jen ve složce na disku nebo na serveru SFTP."));
		}
	}

	private async Task EditRemoteAsync(IFileSystem fs, FileEntry entry)
	{
		RequireWritable(fs);
		RemoteEdit? edit = _edits.LastOrDefault(e => e.FileSystem == fs && e.Entry.Path == entry.Path);
		// Když se soubor na serveru od stažení změnil, stáhne se znovu. Starý se hlídá dál, může být ještě v editoru.
		if (edit == null || !File.Exists(edit.LocalPath) || (!edit.HasUnsaved && !await Task.Run(() => edit.IsRemoteUnchangedAsync())))
		{
			edit = null;
			Exception? error = null;
			await _jobs.RunAsync(L.F($"Stahuji {entry.Name}"), async job =>
			{
				try
				{
					edit = await RemoteEdit.StartAsync(fs, entry.Path, (current, ct) => _state.MaterializeAsync(fs, current, ct), job.Token);
				}
				catch (Exception ex) when (ex is not OperationCanceledException)
				{
					error = ex;
				}
				return new OperationResult(1, 0, Array.Empty<OperationError>());
			}, fs);
			if (error != null)
			{
				throw new IOException(error.Message, error);
			}
			if (edit == null)
			{
				throw new OperationCanceledException();
			}
			_edits.Add(edit);
		}
		OpenInEditor(edit.LocalPath);
	}

	private async Task SaveEditsAsync(Func<RemoteEdit, bool> which)
	{
		if (_savingEdits)
		{
			return;
		}
		_savingEdits = true;
		try
		{
			foreach (RemoteEdit edit in _edits.Where(which).ToList())
			{
				await SaveEditAsync(edit);
			}
		}
		finally
		{
			_savingEdits = false;
		}
	}

	private async Task SaveEditAsync(RemoteEdit edit)
	{
		string name = edit.Entry.Name;
		bool overwrite = false;
		while (true)
		{
			RemoteSave? result = null;
			string error = L.T("Nahrávání bylo zrušeno.");
			await _jobs.RunAsync(L.F($"Ukládám {name} na server"), async job =>
			{
				try
				{
					result = await edit.SaveAsync(overwrite, job.Token);
				}
				catch (Exception ex) when (ex is not OperationCanceledException)
				{
					error = ex.Message;
				}
				return new OperationResult(1, 0, Array.Empty<OperationError>());
			}, edit.FileSystem);
			switch (result)
			{
			case RemoteSave.Saved:
				await RefreshAsync();
				return;
			case RemoteSave.Unchanged:
				return;
			case RemoteSave.Conflict:
				if (!await Dialogs.ConfirmAsync(this, L.T("Soubor na serveru se změnil"), L.F($"Soubor „{name}“ na serveru od stažení někdo změnil nebo smazal. Přepsat ho tvou verzí?"), L.T("Přepsat")))
				{
					edit.Skip();
					return;
				}
				overwrite = true;
				break;
			default:
				if (!await Dialogs.ConfirmAsync(this, L.T("Uložení na server se nepovedlo"), L.F($"Soubor „{name}“ se nenahrál a na serveru může být neúplný.\n\n{error}\n\nTvoje verze zatím zůstává v:\n{edit.LocalPath}"), L.T("Zkusit znovu")))
				{
					edit.Skip();
					return;
				}
				break;
			}
		}
	}

	private List<string> EditedOn(IFileSystem server)
	{
		return _edits.Where(e => e.FileSystem == server && File.Exists(e.LocalPath)).Select(e => e.Entry.Name).Distinct().ToList();
	}

	private IEnumerable<Window> WindowsOn(IFileSystem server)
	{
		return OwnedWindows.Where(w => w is IServerWindow window && window.Uses(server));
	}

	private bool IsUsed(IFileSystem server)
	{
		return Left.Vm.Tabs.Concat(Right.Vm.Tabs).Any(t => t.Uses(server)) || _jobs.Running.Any(j => j.Uses.Contains(server)) || WindowsOn(server).Any();
	}

	/// <summary>Odpojí servery, které už nikdo nepoužívá. Volá se po zavření záložky nebo okna a po každé úloze.</summary>
	/// <param name="closed">Server právě zavřené záložky. Jen u něj se smí ptát.</param>
	private async Task ReleaseServersAsync(IFileSystem? closed)
	{
		if (_holdServers > 0)
		{
			return;
		}
		foreach (IFileSystem server in _state.Servers.Where(s => !IsUsed(s)))
		{
			// Soubor otevřený v editoru se má po uložení ještě nahrát a v terminálu může něco běžet.
			if (server == closed || (EditedOn(server).Count == 0 && !Terminals.IsOpenOn(server)))
			{
				await DisconnectAsync(server);
			}
		}
	}

	private void ReleaseServers(IFileSystem? closed = null)
	{
		// Až doběhne kód, který na úlohu nebo okno čekal.
		Dispatcher.UIThread.Post(async () => await GuardAsync(() => ReleaseServersAsync(closed)), DispatcherPriority.Background);
	}

	/// <summary>Ukončí spojení a zavře všechno, co je na serveru otevřené. Vrátí false, když si to uživatel rozmyslel.</summary>
	private async Task<bool> DisconnectAsync(IFileSystem server)
	{
		_holdServers++;
		try
		{
			await SaveEditsAsync(e => e.FileSystem == server && e.HasUnsaved);
			List<string> warnings = new List<string>();
			List<string> jobs = _jobs.Running.Where(j => j.Uses.Contains(server)).Select(j => j.Title).ToList();
			if (jobs.Count > 0)
			{
				warnings.Add(L.F($"Přeruší se rozpracované úlohy:\n{string.Join("\n", jobs)}"));
			}
			List<string> edited = EditedOn(server);
			if (edited.Count > 0)
			{
				warnings.Add(L.F($"Jestli máš tyhle soubory ještě otevřené v editoru, další změny se už na server nenahrají:\n{string.Join("\n", edited)}"));
			}
			if (Terminals.IsOpenOn(server))
			{
				warnings.Add(L.T("Zavře se i terminál na serveru."));
			}
			if (warnings.Count > 0 && !await Dialogs.ConfirmAsync(this, L.F($"Odpojit „{server.DisplayName}“?"), string.Join("\n\n", warnings), L.T("Odpojit")))
			{
				return false;
			}
			foreach (JobVm job in _jobs.Running.Where(j => j.Uses.Contains(server)).ToList())
			{
				job.CancelCommand.Execute(null);
			}
			// Přerušené kopírování po sobě na serveru ještě uklízí nedokončený soubor.
			for (int i = 0; i < 100 && _jobs.Running.Any(j => j.Uses.Contains(server)); i++)
			{
				await Task.Delay(100);
			}
			foreach (Window window in WindowsOn(server).ToList())
			{
				window.Close();
			}
			Terminals.CloseOn(server);
			_edits.RemoveAll(e => e.FileSystem == server);
			if (_clip?.Source.FileSystem == server)
			{
				_clip = null;
			}
			Left.Vm.CloseServer(server);
			Right.Vm.CloseServer(server);
			await _state.DisconnectAsync(server);
			return true;
		}
		finally
		{
			_holdServers--;
		}
	}

	/// <summary>Před zavřením nahraje, co se ještě nestihlo. Vrátí false, když uživatel nechce o změny přijít.</summary>
	private async Task<bool> FinishEditsAsync()
	{
		await SaveEditsAsync(e => e.HasUnsaved);
		List<string> names = _edits.Where(e => e.HasUnsaved).Select(e => e.Entry.Name).ToList();
		return names.Count == 0 || await Dialogs.ConfirmAsync(this, L.T("Změny nejsou na serveru"), L.F($"Tyhle upravené soubory se nenahrály a zavřením o změny přijdeš:\n\n{string.Join("\n", names)}"), L.T("Přesto zavřít"));
	}
}

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Twinfile.Core.Localization;

namespace Twinfile.Core.Git;

/// <param name="Remote">Větev je zatím jen na serveru; jméno pak začíná jménem serveru (origin/…).</param>
public sealed record GitBranch(string Name, bool Remote, bool Current);

/// <param name="Refs">Větve a značky, které na commit ukazují; první je ta aktuální.</param>
public sealed record GitCommit(string Id, string ShortId, IReadOnlyList<string> Parents, IReadOnlyList<string> Refs, string Author, DateTime TimeUtc, string Subject);

/// <param name="Path">Cesta od kořene repozitáře; u smazaného souboru ta původní.</param>
public sealed record GitCommitFile(string Path, string? OldPath, GitState State);

/// <summary>Volá nainstalovaný git, takže platí uživatelovo nastavení, přihlášení i hooky.</summary>
public static class GitClient
{
	public static async Task<GitSnapshot?> StatusAsync(string directory, CancellationToken ct = default)
	{
		try
		{
			Result root = await StartAsync(directory, null, ct, "rev-parse", "--show-toplevel", "--show-cdup");
			if (root.ExitCode != 0)
			{
				return null;
			}
			string[] lines = root.Text.Split('\n');
			string path = lines[0].TrimEnd('\r');
			// Git vrací skutečné umístění. Na připojeném disku nebo za odkazem by pak cesty neodpovídaly otevřené složce.
			string opened = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(directory, lines[1].TrimEnd('\r'))));
			if (Path.Exists(Path.Combine(opened, ".git")))
			{
				path = opened;
			}
			Result status = await StartAsync(path, null, ct, "status", "--porcelain=v2", "--branch", "-z");
			return status.ExitCode == 0 ? GitSnapshot.Parse(path, status.Text) : null;
		}
		catch (Win32Exception)
		{
			// Git není nainstalovaný.
			return null;
		}
	}

	/// <summary>Větve od naposledy použité. Ze serveru jen ty, které tu ještě nejsou.</summary>
	public static async Task<IReadOnlyList<GitBranch>> BranchesAsync(string root, CancellationToken ct = default)
	{
		string text = await RunAsync(root, ct, "for-each-ref", "--sort=-committerdate",
			"--format=%(HEAD)%00%(refname)%00%(symref)", "refs/heads", "refs/remotes");
		List<GitBranch> local = new List<GitBranch>();
		List<GitBranch> remote = new List<GitBranch>();
		foreach (string line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
		{
			string[] parts = line.TrimEnd('\r').Split('\0');
			if (parts[1].StartsWith("refs/heads/", StringComparison.Ordinal))
			{
				local.Add(new GitBranch(parts[1]["refs/heads/".Length..], false, parts[0] == "*"));
			}
			else if (parts[2] == "")
			{
				remote.Add(new GitBranch(parts[1]["refs/remotes/".Length..], true, false));
			}
		}
		HashSet<string> known = local.Select(b => b.Name).ToHashSet();
		return local.Concat(remote.Where(b => !known.Contains(b.Name[(b.Name.IndexOf('/') + 1)..]))).ToList();
	}

	public static Task SwitchAsync(string root, GitBranch branch, CancellationToken ct = default)
	{
		return branch.Remote
			? RunAsync(root, ct, "switch", "--track", branch.Name)
			: RunAsync(root, ct, "switch", "--no-guess", branch.Name);
	}

	public static Task CreateBranchAsync(string root, string name, CancellationToken ct = default)
	{
		return RunAsync(root, ct, "switch", "-c", name);
	}

	/// <summary>Sloučí větev do aktuální. Při konfliktu zůstane slučování rozdělané.</summary>
	public static async Task MergeAsync(string root, GitBranch branch, CancellationToken ct = default)
	{
		try
		{
			// Celé jméno, aby nerozhodla stejnojmenná značka; popis by ho ale opsal, proto vlastní.
			string message = (branch.Remote ? "Merge remote-tracking branch '" : "Merge branch '") + branch.Name + "'";
			await RunAsync(root, ct, "merge", "--no-edit", "-m", message, FullName(branch));
		}
		catch (IOException) when (!ct.IsCancellationRequested)
		{
			if (await IsMergingAsync(root, ct))
			{
				throw new IOException(L.T("Některé změny si odporují. Uprav soubory označené jako konflikt a pak dej commit, nebo slučování zruš."));
			}
			throw;
		}
	}

	public static async Task<bool> IsMergingAsync(string root, CancellationToken ct = default)
	{
		return (await StartAsync(root, null, ct, "rev-parse", "--verify", "--quiet", "MERGE_HEAD")).ExitCode == 0;
	}

	public static Task AbortMergeAsync(string root, CancellationToken ct = default)
	{
		return RunAsync(root, ct, "merge", "--abort");
	}

	/// <summary>Přehraje commity aktuální větve nad jinou větev. Při konfliktu zůstane rebase rozdělaný.</summary>
	public static Task RebaseAsync(string root, GitBranch branch, CancellationToken ct = default)
	{
		return RebaseStepAsync(root, ct, FullName(branch));
	}

	/// <summary>Soubory vezme tak, jak teď jsou; v žádném nesmí zůstat značky konfliktu.</summary>
	public static async Task ContinueRebaseAsync(string root, CancellationToken ct = default)
	{
		GitSnapshot status = await StatusAsync(root, ct) ?? throw new IOException(L.T("Tahle složka není v repozitáři Gitu."));
		foreach (GitChange change in status.Changes.Where(c => c.State == GitState.Conflicted))
		{
			string file = Path.Combine(root, change.Path.Replace('/', Path.DirectorySeparatorChar));
			if (File.Exists(file) && await HasConflictMarksAsync(file, ct))
			{
				throw new IOException(L.F($"V souboru „{change.Path}“ je pořád konflikt. Vyřeš ho a pak pokračuj."));
			}
		}
		// Rebase začíná jen bez rozdělaných změn, takže všechno změněné patří k řešení konfliktu.
		await RunAsync(root, ct, "add", "-u");
		await RebaseStepAsync(root, ct, "--continue");
	}

	public static Task AbortRebaseAsync(string root, CancellationToken ct = default)
	{
		return RunAsync(root, ct, "rebase", "--abort");
	}

	public static async Task<bool> IsRebasingAsync(string root, CancellationToken ct = default)
	{
		Result result = await StartAsync(root, null, ct, "rev-parse", "--git-path", "rebase-merge", "--git-path", "rebase-apply");
		return result.ExitCode == 0 && result.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Any(p => Directory.Exists(Path.Combine(root, p.TrimEnd('\r'))));
	}

	/// <summary>Přepsal by rebase i commity, které už jsou na serveru? Obyčejný push by pak neprošel.</summary>
	public static async Task<bool> RebaseRewritesPushedAsync(string root, GitBranch branch, CancellationToken ct = default)
	{
		Result pushed = await StartAsync(root, null, ct, "merge-base", "HEAD", "@{upstream}");
		return pushed.ExitCode == 0 && (await RunAsync(root, ct, "rev-list", "--count", pushed.Text.Trim(), "^" + FullName(branch))).Trim() != "0";
	}

	private static async Task RebaseStepAsync(string root, CancellationToken ct, string what)
	{
		try
		{
			await RunAsync(root, ct, "rebase", what);
		}
		catch (IOException) when (!ct.IsCancellationRequested)
		{
			if (await IsRebasingAsync(root, ct) && (await StatusAsync(root, ct))?.Changes.Any(c => c.State == GitState.Conflicted) == true)
			{
				throw new IOException(L.T("Některé změny si odporují. Uprav soubory označené jako konflikt a pak dej Pokračovat v rebase, nebo rebase zruš."));
			}
			throw;
		}
	}

	private static async Task<bool> HasConflictMarksAsync(string file, CancellationToken ct)
	{
		await foreach (string line in File.ReadLinesAsync(file, ct))
		{
			if (line.StartsWith("<<<<<<< ", StringComparison.Ordinal) || line.StartsWith(">>>>>>> ", StringComparison.Ordinal))
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>Jsou všechny commity větve i v té aktuální? Pokud ne, smazáním by se ztratily.</summary>
	public static async Task<bool> IsMergedAsync(string root, GitBranch branch, CancellationToken ct = default)
	{
		return (await StartAsync(root, null, ct, "merge-base", "--is-ancestor", FullName(branch), "HEAD")).ExitCode == 0;
	}

	/// <summary>Smaže místní větev, i nesloučenou; ověření je na volajícím (<see cref="IsMergedAsync"/>).</summary>
	public static Task DeleteBranchAsync(string root, GitBranch branch, CancellationToken ct = default)
	{
		return branch.Remote ? throw new ArgumentException(null, nameof(branch)) : RunAsync(root, ct, "branch", "-D", "--", branch.Name);
	}

	private static string FullName(GitBranch branch) => (branch.Remote ? "refs/remotes/" : "refs/heads/") + branch.Name;

	/// <summary>Vrátí soubory do stavu z posledního commitu.</summary>
	/// <param name="remove">Dostane soubory, které se přepíšou nebo zmizí, a má je uklidit (do koše).</param>
	public static async Task DiscardAsync(string root, IReadOnlyList<GitChange> changes, Func<IReadOnlyCollection<string>, Task> remove, CancellationToken ct = default)
	{
		if (changes.Any(c => c.State == GitState.Conflicted))
		{
			throw new IOException(L.T("Soubor s konfliktem takhle zahodit nejde. Vyřeš ho, nebo zruš celé slučování."));
		}
		if (changes.Any(c => IsBehindLink(root, c.Path) || (c.OldPath != null && IsBehindLink(root, c.OldPath))))
		{
			throw new IOException(L.T("Složku nahradil odkaz jinam, takže by se smazaly soubory mimo repozitář. Nejdřív odkaz odstraň."));
		}
		string[] tracked = changes.Where(c => c.State != GitState.Untracked)
			.SelectMany(c => c.OldPath == null ? new[] { c.Path } : new[] { c.Path, c.OldPath }).ToArray();
		if (tracked.Length > 0)
		{
			// Ověřit dřív, než soubory zmizí: bez commitu není z čeho je vrátit.
			await RunAsync(root, ct, "rev-parse", "--verify", "--quiet", "HEAD");
		}
		string[] present = changes.Select(c => (c.Path, Full: Path.Combine(root, c.Path.Replace('/', Path.DirectorySeparatorChar))))
			.Where(p => File.Exists(p.Full) || (p.Path.EndsWith('/') && Directory.Exists(p.Full)))
			.Select(p => Path.TrimEndingDirectorySeparator(p.Full)).ToArray();
		if (present.Length > 0)
		{
			await remove(present);
		}
		if (tracked.Length > 0)
		{
			await CheckAsync(root, Paths(tracked), CancellationToken.None, "--literal-pathspecs", "restore", "--source=HEAD", "--staged", "--worktree", "--pathspec-from-file=-", "--pathspec-file-nul");
		}
	}

	/// <summary>Vede cesta přes odkaz (i junction)? Soubor za ním do repozitáře nepatří.</summary>
	private static bool IsBehindLink(string root, string path)
	{
		string current = root;
		foreach (string part in path.TrimEnd('/').Split('/').SkipLast(1))
		{
			current = Path.Combine(current, part);
			if (new DirectoryInfo(current) is { Exists: true, LinkTarget: not null })
			{
				return true;
			}
		}
		return false;
	}

	public static Task FetchAsync(string root, CancellationToken ct = default)
	{
		return RunAsync(root, ct, "fetch", "--prune");
	}

	/// <summary>Jen když jde větev posunout bez slučování; jinak skončí chybou a nic nezmění.</summary>
	public static Task PullAsync(string root, CancellationToken ct = default)
	{
		return RunAsync(root, ct, "pull", "--ff-only");
	}

	/// <summary>Větev, která na serveru ještě není, tam založí.</summary>
	public static async Task PushAsync(string root, CancellationToken ct = default)
	{
		GitSnapshot? status = await StatusAsync(root, ct);
		if (status?.Upstream != null)
		{
			await RunAsync(root, ct, "push");
			return;
		}
		string[] remotes = (await RunAsync(root, ct, "remote")).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
		string remote = remotes.FirstOrDefault(r => r == "origin") ?? remotes.FirstOrDefault()
			?? throw new IOException(L.T("Repozitář nemá nastavený žádný server."));
		await RunAsync(root, ct, "push", "-u", remote, "HEAD");
	}

	/// <summary>Odloží všechny změny i nové soubory.</summary>
	public static Task StashAsync(string root, CancellationToken ct = default)
	{
		return RunAsync(root, ct, "stash", "push", "--include-untracked");
	}

	public static Task StashPopAsync(string root, CancellationToken ct = default)
	{
		return RunAsync(root, ct, "stash", "pop");
	}

	public static async Task<bool> HasStashAsync(string root, CancellationToken ct = default)
	{
		return (await StartAsync(root, null, ct, "rev-parse", "--verify", "--quiet", "refs/stash")).ExitCode == 0;
	}

	/// <summary>Commitne jen vybrané změny. Co bylo připravené (staged) a vybrané není, zůstane připravené.</summary>
	/// <param name="all">Vybrané je všechno. Při slučování jinak commitnout nejde.</param>
	public static async Task CommitAsync(string root, IReadOnlyList<GitChange> changes, bool all, string message, CancellationToken ct = default)
	{
		string[] toAdd = changes.Where(c => c.InWorkTree).Select(c => c.Path).ToArray();
		if (toAdd.Length > 0)
		{
			await CheckAsync(root, Paths(toAdd), ct, "--literal-pathspecs", "add", "-A", "--pathspec-from-file=-", "--pathspec-file-nul");
		}
		if (all)
		{
			await RunAsync(root, ct, "commit", "-m", message);
			return;
		}
		IEnumerable<string> paths = changes.SelectMany(c => c.OldPath == null ? new[] { c.Path } : new[] { c.Path, c.OldPath });
		await CheckAsync(root, Paths(paths), ct, "--literal-pathspecs", "commit", "-m", message, "--only", "--pathspec-from-file=-", "--pathspec-file-nul");
	}

	/// <summary>
	/// Uložený obsah souboru v commitu, nebo null, když v něm není. Bez filtrů, protože ty si repozitář
	/// nastavuje sám a spouštějí programy; soubor z LFS se proto ukáže jen jako odkaz.
	/// </summary>
	public static async Task<byte[]?> CommittedAsync(string root, string path, string revision = "HEAD", CancellationToken ct = default)
	{
		Result result = await StartAsync(root, null, ct, "cat-file", "blob", revision + ":" + path);
		if (result.ExitCode == 0)
		{
			return result.Output;
		}
		// V částečném klonu soubor v commitu je, jen jeho obsah není stažený. Nesmí to vypadat jako prázdný soubor.
		if ((await StartAsync(root, null, ct, "rev-parse", "--verify", "--quiet", revision + ":" + path)).ExitCode == 0
			&& (await StartAsync(root, null, ct, "cat-file", "-t", revision + ":" + path)).ExitCode != 0)
		{
			throw new IOException(L.T("Obsah souboru není v tomto repozitáři stažený."));
		}
		return null;
	}

	/// <summary>
	/// Poslední commity všech větví, potomci vždy před rodiči. Podpisy se neověřují: nastavení cizího repozitáře
	/// by při tom mohlo spustit libovolný program.
	/// </summary>
	public static async Task<IReadOnlyList<GitCommit>> LogAsync(string root, int count, CancellationToken ct = default)
	{
		Result result = await StartAsync(root, null, ct, "log", "-z", "-n", count.ToString(), "--topo-order", "--decorate=full", "--no-show-signature",
			"--format=%H%x1f%h%x1f%P%x1f%D%x1f%an%x1f%ct%x1f%s", "HEAD", "--branches", "--remotes", "--tags");
		// Repozitář bez commitů končí chybou.
		return result.ExitCode != 0
			? Array.Empty<GitCommit>()
			: result.Text.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(line =>
			{
				string[] parts = line.Split('\u001f', 7);
				return new GitCommit(parts[0], parts[1], parts[2].Split(' ', StringSplitOptions.RemoveEmptyEntries), RefNames(parts[3]),
					parts[4], DateTimeOffset.FromUnixTimeSeconds(long.Parse(parts[5])).UtcDateTime, parts[6]);
			}).ToList();
	}

	public static async Task<string> MessageAsync(string root, GitCommit commit, CancellationToken ct = default)
	{
		return (await RunAsync(root, ct, "log", "-1", "--no-show-signature", "--format=%B", commit.Id)).Trim();
	}

	/// <summary>Soubory změněné commitem; u sloučení proti větvi, do které se slučovalo.</summary>
	public static async Task<IReadOnlyList<GitCommitFile>> FilesAsync(string root, GitCommit commit, CancellationToken ct = default)
	{
		string[] what = commit.Parents.Count == 0 ? new[] { "--root", commit.Id } : new[] { commit.Parents[0], commit.Id };
		Task<string> Diff(string renames) => RunAsync(root, ct, new[] { "diff-tree", "-r", "-z", renames, "--no-commit-id", "--name-status" }.Concat(what).ToArray());
		string text;
		try
		{
			text = await Diff("-M");
		}
		catch (IOException) when (!ct.IsCancellationRequested)
		{
			// Přejmenování se hledá podle obsahu a ten v částečném klonu být nemusí.
			text = await Diff("--no-renames");
		}
		string[] parts = text.Split('\0', StringSplitOptions.RemoveEmptyEntries);
		List<GitCommitFile> files = new List<GitCommitFile>();
		for (int i = 0; i + 1 < parts.Length; i += 2)
		{
			char kind = parts[i][0];
			if (kind is 'R' or 'C' && i + 2 < parts.Length)
			{
				files.Add(new GitCommitFile(parts[i + 2], parts[i + 1], GitState.Renamed));
				i++;
				continue;
			}
			files.Add(new GitCommitFile(parts[i + 1], null, kind switch { 'A' => GitState.Added, 'D' => GitState.Deleted, _ => GitState.Modified }));
		}
		return files;
	}

	private static IReadOnlyList<string> RefNames(string decoration)
	{
		List<string> names = new List<string>();
		foreach (string part in decoration.Split(", ", StringSplitOptions.RemoveEmptyEntries))
		{
			string name = part.Replace("HEAD -> ", "").Replace("tag: ", "");
			// Odkaz na výchozí větev serveru (origin/HEAD) nic nového neříká.
			if (!name.EndsWith("/HEAD", StringComparison.Ordinal))
			{
				names.Add(name.Replace("refs/heads/", "").Replace("refs/remotes/", "").Replace("refs/tags/", ""));
			}
		}
		return names;
	}

	private static string Paths(IEnumerable<string> paths) => string.Join('\0', paths);

	private static Task<string> RunAsync(string root, CancellationToken ct, params string[] args) => CheckAsync(root, null, ct, args);

	private static async Task<string> CheckAsync(string root, string? input, CancellationToken ct, params string[] args)
	{
		Result result;
		try
		{
			result = await StartAsync(root, input, ct, args);
		}
		catch (Win32Exception ex)
		{
			throw new IOException(L.F($"Git nejde spustit: {ex.Message}"), ex);
		}
		if (result.ExitCode != 0)
		{
			string message = result.Error.Trim() is { Length: > 0 } error ? error : result.Text.Trim();
			throw new IOException(message == "" ? L.F($"Git skončil s kódem {result.ExitCode}.") : message);
		}
		return result.Text;
	}

	private sealed record Result(int ExitCode, byte[] Output, string Error)
	{
		public string Text => Encoding.UTF8.GetString(Output);
	}

	/// <summary>Jen příkazy, které spustil uživatel. Pouhé prohlížení repozitáře se k serveru připojit nesmí.</summary>
	private static bool MayDownload(string[] args)
	{
		return args.First(a => !a.StartsWith('-')) is "fetch" or "pull" or "push" or "switch" or "merge" or "rebase" or "stash" or "add" or "commit" or "restore";
	}

	private static async Task<Result> StartAsync(string directory, string? input, CancellationToken ct, params string[] args)
	{
		ProcessStartInfo start = new ProcessStartInfo("git")
		{
			WorkingDirectory = directory,
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
			CreateNoWindow = true,
			StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
			StandardErrorEncoding = Encoding.UTF8
		};
		start.ArgumentList.Add("-c");
		start.ArgumentList.Add("core.fsmonitor=false");
		foreach (string arg in args)
		{
			start.ArgumentList.Add(arg);
		}
		start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
		// Na dotaz v neviditelné konzoli by nikdo neodpověděl.
		start.Environment["GIT_TERMINAL_PROMPT"] = "0";
		start.Environment["GIT_EDITOR"] = "true";
		if (!MayDownload(args))
		{
			// Chybějící obsah by si git stáhl sám a přitom spustil program z nastavení cizího repozitáře.
			// Starší git první proměnnou nezná, proto i zákaz všech protokolů.
			start.Environment["GIT_NO_LAZY_FETCH"] = "1";
			start.Environment["GIT_ALLOW_PROTOCOL"] = "";
		}
		using Process process = Process.Start(start)!;
		try
		{
			using MemoryStream output = new MemoryStream();
			Task reading = process.StandardOutput.BaseStream.CopyToAsync(output, ct);
			Task<string> error = process.StandardError.ReadToEndAsync(ct);
			try
			{
				await process.StandardInput.WriteAsync((input ?? "").AsMemory(), ct);
				process.StandardInput.Close();
			}
			catch (IOException)
			{
				// Git skončil dřív, než si vstup přečetl; důvod je v chybovém výstupu.
			}
			await Task.WhenAll(reading, error);
			await process.WaitForExitAsync(ct);
			return new Result(process.ExitCode, output.ToArray(), error.Result);
		}
		catch (OperationCanceledException)
		{
			try
			{
				process.Kill(entireProcessTree: true);
			}
			catch (InvalidOperationException)
			{
			}
			throw;
		}
	}
}

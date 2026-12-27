using System.Diagnostics;
using Twinfile.Core.Git;

namespace Twinfile.Core.Tests;

/// <summary>Skutečný git nad dočasným repozitářem; „server“ je složka vedle něj. Třídy jsou tři, aby běžely souběžně.</summary>
public abstract class GitRepositoryTest : IDisposable
{
	private protected readonly TestFolder _t = new();

	protected string Root => _t["repo"];

	protected GitRepositoryTest()
	{
		Directory.CreateDirectory(Root);
		Git("init", "-q", "-b", "main");
		Git("config", "user.name", "Test");
		Git("config", "user.email", "test@example.invalid");
		Git("config", "commit.gpgsign", "false");
		Git("config", "core.hooksPath", "nic");
		Git("config", "core.autocrlf", "false");
		_t.Write("repo/a.txt", "a");
		_t.Write("repo/b.txt", "b");
		Git("add", "-A");
		Git("commit", "-q", "-m", "první");
	}

	public void Dispose()
	{
		// Objekty gitu jsou jen pro čtení a Windows by je nesmazaly.
		foreach (string file in Directory.EnumerateFiles(_t["."], "*", SearchOption.AllDirectories))
		{
			File.SetAttributes(file, FileAttributes.Normal);
		}
		_t.Dispose();
	}

	protected string Git(params string[] args) => GitIn(Root, args);

	protected static string GitIn(string directory, params string[] args)
	{
		ProcessStartInfo start = new("git", args) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8, CreateNoWindow = true };
		using Process process = Process.Start(start)!;
		string output = process.StandardOutput.ReadToEnd();
		string error = process.StandardError.ReadToEnd();
		process.WaitForExit();
		Assert.True(process.ExitCode == 0, error);
		return output.Trim().Replace("\r", "");
	}

	protected async Task<GitSnapshot> Status() => (await GitClient.StatusAsync(Root))!;

	protected async Task Commit(string message, params string[] paths)
	{
		List<GitChange> all = (await Status()).Changes;
		List<GitChange> chosen = all.Where(c => paths.Contains(c.Path)).ToList();
		Assert.Equal(paths.Length, chosen.Count);
		await GitClient.CommitAsync(Root, chosen, chosen.Count == all.Count, message);
	}

	protected string LastFiles() => Git("-c", "core.quotepath=false", "show", "--name-status", "--no-renames", "--format=", "HEAD").Replace('\t', ' ');

	protected void AddServer()
	{
		GitIn(_t["."], "init", "-q", "--bare", "-b", "main", _t["server.git"]);
		Git("remote", "add", "origin", _t["server.git"]);
	}
}

public sealed class GitBranchTests : GitRepositoryTest
{
	/// <summary>Stejně se chová i připojený disk: git vrací skutečné umístění, panel ale ukazuje to otevřené.</summary>
	[Theory]
	[InlineData("odkaz")]
	[InlineData("odkaz/slozka")]
	public async Task Changes_are_found_in_a_repository_opened_through_a_link(string opened)
	{
		_t.Write("repo/slozka/novy.txt", "x");
		_t.Link("odkaz", "repo");

		GitSnapshot status = (await GitClient.StatusAsync(_t[opened]))!;

		Assert.Equal(_t["odkaz"], status.Root);
		Assert.Single(status.Changes);
	}

	/// <summary>Odkaz dovnitř repozitáře nesmí za kořen vydávat složku, ve které leží.</summary>
	[Fact]
	public async Task Link_into_a_repository_keeps_the_real_root()
	{
		_t.Write("repo/slozka/novy.txt", "x");
		_t.Link("odkaz", "repo/slozka");

		Assert.Equal(Root, (await GitClient.StatusAsync(_t["odkaz"]))!.Root);
	}

	[Fact]
	public async Task Branch_can_be_created_and_switched()
	{
		await GitClient.CreateBranchAsync(Root, "feat/žluťoučká");
		Assert.Equal("feat/žluťoučká", (await Status()).Branch);
		IReadOnlyList<GitBranch> branches = await GitClient.BranchesAsync(Root);
		Assert.Equal(["feat/žluťoučká", "main"], branches.Select(b => b.Name).Order());
		Assert.Equal("feat/žluťoučká", branches.Single(b => b.Current).Name);

		await GitClient.SwitchAsync(Root, branches.Single(b => b.Name == "main"));
		Assert.Equal("main", (await Status()).Branch);
	}

	[Theory]
	[InlineData("--orphan")]
	[InlineData("a b")]
	[InlineData("main")]
	public async Task Bad_branch_name_reports_the_reason(string name)
	{
		IOException error = await Assert.ThrowsAsync<IOException>(() => GitClient.CreateBranchAsync(Root, name));
		Assert.NotEmpty(error.Message);
		Assert.Equal("main", (await Status()).Branch);
	}

	[Fact]
	public async Task Switch_does_not_overwrite_local_changes()
	{
		await GitClient.CreateBranchAsync(Root, "other");
		_t.Write("repo/a.txt", "other");
		await Commit("jiná", "a.txt");
		_t.Write("repo/a.txt", "rozdělané");

		await Assert.ThrowsAsync<IOException>(() => GitClient.SwitchAsync(Root, new GitBranch("main", false, false)));
		Assert.Equal("rozdělané", _t.Read("repo/a.txt"));
	}

	[Fact]
	public async Task Empty_repository_and_plain_folder_do_not_fail()
	{
		string empty = _t["prázdný"];
		Directory.CreateDirectory(empty);
		GitIn(empty, "init", "-q");
		Assert.Empty(await GitClient.LogAsync(empty, 10));
		Assert.Empty(await GitClient.BranchesAsync(empty));
	}
}

public sealed class GitCommitTests : GitRepositoryTest
{
	[Fact]
	public async Task Commit_takes_only_chosen_files_and_keeps_the_rest_staged()
	{
		_t.Write("repo/a.txt", "a2");
		_t.Write("repo/b.txt", "b2");
		_t.Write("repo/nový [1].txt", "n");
		Git("add", "b.txt");

		await Commit("výběr\n\npopis", "a.txt", "nový [1].txt");

		Assert.Equal("M a.txt\nA nový [1].txt", LastFiles());
		Assert.Equal("výběr\n\npopis", Git("log", "-1", "--format=%B"));
		Assert.Equal("M  b.txt", Git("status", "--porcelain"));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Commit_handles_deleted_renamed_and_new_folder(bool staged)
	{
		File.Delete(_t["repo/a.txt"]);
		_t.Write("repo/složka/x.txt", "x");
		_t.Write("repo/zůstane.txt", "z");
		if (staged)
		{
			Git("add", "a.txt");
			Git("mv", "b.txt", "c.txt");
		}

		await Commit("změny", staged ? ["a.txt", "c.txt", "složka/"] : ["a.txt", "složka/"]);

		Assert.Equal(staged ? "D a.txt\nD b.txt\nA c.txt\nA složka/x.txt" : "D a.txt\nA složka/x.txt", LastFiles());
		Assert.Equal(["zůstane.txt"], (await Status()).Changes.Select(c => c.Path));
	}

	[Fact]
	public async Task Repository_settings_cannot_run_a_program_when_reading()
	{
		_t.Write("repo/.gitattributes", "*.txt filter=x");
		Git("add", "-A");
		Git("commit", "-q", "-m", "druhý");
		string command = "echo spuštěno > \"" + _t["stopa"].Replace('\\', '/') + "\"; cat";
		Git("config", "filter.x.smudge", command);
		Git("config", "log.showSignature", "true");
		Git("config", "gpg.program", _t["není"]);

		Assert.Equal("a"u8.ToArray(), await GitClient.CommittedAsync(Root, "a.txt"));
		Assert.Equal(2, (await GitClient.LogAsync(Root, 10)).Count);
		Assert.False(File.Exists(_t["stopa"]));
	}

	[Fact]
	public async Task Committed_content_and_log_are_read()
	{
		_t.Write("repo/a.txt", "a2");
		Assert.Equal("a"u8.ToArray(), await GitClient.CommittedAsync(Root, "a.txt"));
		Assert.Null(await GitClient.CommittedAsync(Root, "není.txt"));
		GitCommit commit = Assert.Single(await GitClient.LogAsync(Root, 10));
		Assert.Equal(("Test", "první"), (commit.Author, commit.Subject));
		Assert.Equal(["main"], commit.Refs);
		Assert.Empty(commit.Parents);
	}
}

public sealed class GitServerTests : GitRepositoryTest
{
	[Fact]
	public async Task Merge_with_conflict_can_be_finished()
	{
		await GitClient.CreateBranchAsync(Root, "other");
		_t.Write("repo/a.txt", "other");
		await Commit("jiná", "a.txt");
		await GitClient.SwitchAsync(Root, new GitBranch("main", false, false));
		_t.Write("repo/a.txt", "main");
		await Commit("hlavní", "a.txt");
		Assert.ThrowsAny<Exception>(() => Git("merge", "other"));
		Assert.Equal(GitState.Conflicted, (await Status()).Changes.Single().State);

		_t.Write("repo/a.txt", "sloučené");
		await Commit("sloučení", "a.txt");
		Assert.Equal(3, Git("log", "-1", "--format=%h %p").Split(' ').Length);

		IReadOnlyList<GitGraphRow> rows = GitGraph.Layout(await GitClient.LogAsync(Root, 10));
		Assert.Equal(4, rows.Count);
		Assert.Equal(["main"], rows[0].Commit.Refs);
		Assert.Equal(["other"], rows.Single(r => r.Commit.Subject == "jiná").Commit.Refs);
		Assert.Equal([0, 0], [rows[0].Column, rows[^1].Column]);
	}

	[Fact]
	public async Task Push_pull_and_remote_branches_work()
	{
		await Assert.ThrowsAsync<IOException>(() => GitClient.PushAsync(Root));
		AddServer();
		await GitClient.PushAsync(Root);
		Assert.Equal("origin/main", (await Status()).Upstream);

		GitIn(_t["."], "clone", "-q", _t["server.git"], _t["druhý"]);
		string other = _t["druhý"];
		GitIn(other, "config", "user.name", "Test");
		GitIn(other, "config", "user.email", "test@example.invalid");
		GitIn(other, "commit", "-q", "--allow-empty", "-m", "od jinud");
		await GitClient.PushAsync(other);
		GitIn(other, "switch", "-q", "-c", "feat/x");
		await GitClient.PushAsync(other);

		await GitClient.FetchAsync(Root);
		Assert.Equal(1, (await Status()).Behind);
		await GitClient.PullAsync(Root);
		Assert.Equal("od jinud", (await GitClient.LogAsync(Root, 10))[0].Subject);

		GitBranch remote = (await GitClient.BranchesAsync(Root)).Single(b => b.Remote);
		Assert.Equal("origin/feat/x", remote.Name);
		await GitClient.SwitchAsync(Root, remote);
		Assert.Equal("feat/x", (await Status()).Branch);
		Assert.DoesNotContain(await GitClient.BranchesAsync(Root), b => b.Remote);
	}

	[Fact]
	public async Task Stash_puts_changes_away_and_back()
	{
		_t.Write("repo/a.txt", "a2");
		_t.Write("repo/n.txt", "n");
		Assert.False(await GitClient.HasStashAsync(Root));

		await GitClient.StashAsync(Root);
		Assert.True(await GitClient.HasStashAsync(Root));
		Assert.Empty((await Status()).Changes);

		await GitClient.StashPopAsync(Root);
		Assert.False(await GitClient.HasStashAsync(Root));
		Assert.Equal("a2", _t.Read("repo/a.txt"));
		Assert.Equal("n", _t.Read("repo/n.txt"));
	}
}

public abstract class GitRemovingTest : GitRepositoryTest
{
	protected readonly List<string> _removed = [];

	protected Task Remove(IReadOnlyCollection<string> paths)
	{
		foreach (string path in paths)
		{
			_removed.Add(Path.GetRelativePath(Root, path).Replace('\\', '/'));
			if (Directory.Exists(path))
			{
				Directory.Delete(path, recursive: true);
			}
			else
			{
				File.Delete(path);
			}
		}
		return Task.CompletedTask;
	}
}

public sealed class GitDiscardTests : GitRemovingTest
{
	[Fact]
	public async Task Discarding_returns_the_last_commit_and_hands_over_what_it_replaces()
	{
		_t.Write("repo/a.txt", "změna");
		File.Delete(_t["repo/b.txt"]);
		_t.Write("repo/nová ž/c.txt", "c");
		_t.Write("repo/přidaný.txt", "d");
		Git("add", "přidaný.txt");

		await GitClient.DiscardAsync(Root, (await Status()).Changes, Remove);

		Assert.Equal(("a", "b"), (_t.Read("repo/a.txt"), _t.Read("repo/b.txt")));
		Assert.Empty((await Status()).Changes);
		Assert.Equal(["a.txt", "nová ž", "přidaný.txt"], _removed.Order(StringComparer.Ordinal));
	}

	[Fact]
	public async Task Discarding_one_change_leaves_the_others()
	{
		_t.Write("repo/a.txt", "změna");
		_t.Write("repo/b.txt", "jiná");
		GitChange a = (await Status()).Changes.Single(c => c.Path == "a.txt");
		await GitClient.DiscardAsync(Root, [a], Remove);
		Assert.Equal(("a", "jiná"), (_t.Read("repo/a.txt"), _t.Read("repo/b.txt")));
	}

	[Fact]
	public async Task Files_behind_a_link_are_never_discarded()
	{
		_t.Write("repo/d/c.txt", "c");
		Git("add", "-A");
		Git("commit", "-q", "-m", "složka");
		Directory.Delete(_t["repo/d"], recursive: true);
		_t.Write("jinde/c.txt", "cizí");
		_t.Link("repo/d", "jinde");
		List<GitChange> changes = (await Status()).Changes;
		Assert.Contains(changes, c => c.Path == "d/c.txt");

		await Assert.ThrowsAsync<IOException>(() => GitClient.DiscardAsync(Root, changes, Remove));

		Assert.Empty(_removed);
		Assert.Equal("cizí", _t.Read("jinde/c.txt"));
		Directory.Delete(_t["repo/d"]);
	}

	[Fact]
	public async Task Browsing_a_partial_clone_downloads_nothing()
	{
		_t.Write("repo/a.txt", "a2");
		Git("mv", "b.txt", "z.txt");
		_t.Write("repo/z.txt", "b, trochu jinak");
		Git("add", "-A");
		Git("commit", "-q", "-m", "druhý");
		Git("config", "uploadpack.allowFilter", "true");
		string clone = _t["klon"];
		Git("clone", "-q", "--filter=blob:none", new Uri(Root).AbsoluteUri, clone);
		// Program, který by git při stahování spustil místo obvyklého.
		string trap = _t["past"].Replace('\\', '/');
		GitIn(clone, "config", "remote.origin.uploadpack", $"echo x > '{trap}'; git-upload-pack");

		IReadOnlyList<GitCommit> log = await GitClient.LogAsync(clone, 10);
		Assert.Contains("a.txt", (await GitClient.FilesAsync(clone, log[0])).Select(f => f.Path));
		Assert.Equal("a2", System.Text.Encoding.UTF8.GetString((await GitClient.CommittedAsync(clone, "a.txt"))!));
		await Assert.ThrowsAsync<IOException>(() => GitClient.CommittedAsync(clone, "a.txt", log[1].Id));
		Assert.Null(await GitClient.CommittedAsync(clone, "není.txt"));
		Assert.False(File.Exists(trap));

		// Kontrola, že past opravdu funguje.
		GitIn(clone, "cat-file", "blob", log[1].Id + ":a.txt");
		Assert.True(File.Exists(trap));
	}

	[Fact]
	public async Task Rename_is_discarded_as_a_whole()
	{
		Git("mv", "a.txt", "z.txt");
		await GitClient.DiscardAsync(Root, (await Status()).Changes, Remove);
		Assert.Equal("a", _t.Read("repo/a.txt"));
		Assert.False(File.Exists(_t["repo/z.txt"]));
		Assert.Empty((await Status()).Changes);
	}
}

public sealed class GitMergeTests : GitRemovingTest
{
	[Fact]
	public async Task Merge_conflict_can_be_aborted_and_is_never_discarded()
	{
		GitBranch other = new("jiná/větev", false, false);
		Git("switch", "-q", "-c", other.Name);
		_t.Write("repo/a.txt", "jejich");
		Git("commit", "-qam", "jejich");
		Git("switch", "-q", "main");
		_t.Write("repo/a.txt", "naše");
		Git("commit", "-qam", "naše");

		Assert.False(await GitClient.IsMergedAsync(Root, other));
		await Assert.ThrowsAsync<IOException>(() => GitClient.MergeAsync(Root, other));
		Assert.True(await GitClient.IsMergingAsync(Root));
		await Assert.ThrowsAsync<IOException>(async () => await GitClient.DiscardAsync(Root, (await Status()).Changes, Remove));
		Assert.Empty(_removed);

		await GitClient.AbortMergeAsync(Root);
		Assert.False(await GitClient.IsMergingAsync(Root));
		Assert.Equal("naše", _t.Read("repo/a.txt"));
	}

	[Fact]
	public async Task Rebase_can_be_continued_after_a_conflict_and_aborted()
	{
		GitBranch main = new("main", false, false);
		Git("switch", "-q", "-c", "other");
		_t.Write("repo/a.txt", "jejich\n");
		Git("commit", "-qam", "konflikt");
		_t.Write("repo/c.txt", "c");
		Git("add", "-A");
		Git("commit", "-qm", "čistý");
		string before = Git("rev-parse", "HEAD");
		Git("switch", "-q", "main");
		_t.Write("repo/a.txt", "naše\n");
		Git("commit", "-qam", "hlavní");
		Git("switch", "-q", "other");
		Assert.False(await GitClient.IsRebasingAsync(Root));

		Assert.Contains("rebase", (await Assert.ThrowsAsync<IOException>(() => GitClient.RebaseAsync(Root, main))).Message);
		Assert.True(await GitClient.IsRebasingAsync(Root));
		Assert.Contains("a.txt", (await Assert.ThrowsAsync<IOException>(() => GitClient.ContinueRebaseAsync(Root))).Message);
		await GitClient.AbortRebaseAsync(Root);
		Assert.False(await GitClient.IsRebasingAsync(Root));
		Assert.Equal(before, Git("rev-parse", "HEAD"));

		await Assert.ThrowsAsync<IOException>(() => GitClient.RebaseAsync(Root, main));
		_t.Write("repo/a.txt", "obojí\n");
		await GitClient.ContinueRebaseAsync(Root);
		Assert.False(await GitClient.IsRebasingAsync(Root));
		Assert.Equal("other", (await Status()).Branch);
		Assert.Equal("čistý\nkonflikt\nhlavní\nprvní", Git("log", "--format=%s"));

		// Řešení, po kterém z commitu nic nezbude, rebase taky dokončí.
		Git("reset", "-q", "--hard", before);
		await Assert.ThrowsAsync<IOException>(() => GitClient.RebaseAsync(Root, main));
		_t.Write("repo/a.txt", "naše\n");
		await GitClient.ContinueRebaseAsync(Root);
		Assert.Equal("čistý\nhlavní\nprvní", Git("log", "--format=%s"));
	}

	[Fact]
	public async Task Rebase_of_pushed_commits_is_recognised()
	{
		AddServer();
		GitBranch main = new("main", false, false);
		Git("switch", "-q", "-c", "other");
		_t.Write("repo/c.txt", "c");
		Git("add", "-A");
		Git("commit", "-qm", "druhý");
		Assert.False(await GitClient.RebaseRewritesPushedAsync(Root, main));
		await GitClient.PushAsync(Root);
		Assert.True(await GitClient.RebaseRewritesPushedAsync(Root, main));
		Assert.False(await GitClient.RebaseRewritesPushedAsync(Root, new GitBranch("origin/other", true, false)));
	}

	[Fact]
	public async Task Merged_branch_is_recognised_and_deleted()
	{
		GitBranch other = new("other", false, false);
		Git("switch", "-q", "-c", "other");
		_t.Write("repo/c.txt", "c");
		Git("add", "-A");
		Git("commit", "-q", "-m", "třetí\n\nPodrobný popis");
		Git("switch", "-q", "main");
		_t.Write("repo/b.txt", "b2");
		Git("commit", "-qam", "hlavní");
		await GitClient.MergeAsync(Root, other);
		Assert.Equal("Merge branch 'other'", Git("log", "-1", "--format=%s"));

		IReadOnlyList<GitCommit> log = await GitClient.LogAsync(Root, 10);
		Assert.Equal([new GitCommitFile("c.txt", null, GitState.Added)], await GitClient.FilesAsync(Root, log[0]));
		Assert.Equal(["a.txt", "b.txt"], (await GitClient.FilesAsync(Root, log[^1])).Select(f => f.Path));
		GitCommit third = log.Single(c => c.Subject == "třetí");
		Assert.Equal("třetí\n\nPodrobný popis", await GitClient.MessageAsync(Root, third));
		Assert.Equal("c"u8.ToArray(), await GitClient.CommittedAsync(Root, "c.txt", third.Id));
		Assert.Null(await GitClient.CommittedAsync(Root, "c.txt", third.Parents[0]));

		Assert.True(await GitClient.IsMergedAsync(Root, other));
		await GitClient.DeleteBranchAsync(Root, other);
		Assert.Equal("main", Git("branch", "--format=%(refname:short)"));
	}

	[Fact]
	public async Task Commit_lists_deleted_and_renamed_files()
	{
		File.Delete(_t["repo/b.txt"]);
		Git("mv", "a.txt", "ž.txt");
		Git("add", "-A");
		Git("commit", "-q", "-m", "druhý");
		GitCommit commit = (await GitClient.LogAsync(Root, 1))[0];
		Assert.Equal([new GitCommitFile("b.txt", null, GitState.Deleted), new GitCommitFile("ž.txt", "a.txt", GitState.Renamed)],
			(await GitClient.FilesAsync(Root, commit)).OrderBy(f => f.Path, StringComparer.Ordinal));
	}
}

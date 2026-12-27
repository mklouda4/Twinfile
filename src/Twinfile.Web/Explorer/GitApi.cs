using System.Text.RegularExpressions;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Git;
using Twinfile.Core.Localization;
using Twinfile.Core.Operations;

namespace Twinfile.Web.Explorer;

public sealed record GitCommitRequest(string? Root, string[]? Paths, string? Message);

public sealed record GitDiscardRequest(string? Root, string[]? Paths, bool Permanent);

/// <param name="Branch">Větev, které se příkaz týká; u založení její nové jméno.</param>
public sealed record GitRunRequest(string? Root, string? Action, string? Branch, bool Remote);

/// <summary>
/// Git nad složkou na místním disku. Prohlížeč posílá jen jména: větve i změněné soubory se vždy dohledají
/// v repozitáři, takže se jménem nedá podstrčit přepínač gitu ani soubor odjinud.
/// </summary>
public static partial class GitApi
{
    private const int HistoryLength = 1000;

    private const int DiffLimit = 20 * 1024 * 1024;

    public static void MapGit(this RouteGroupBuilder api)
    {
        api.MapGet("/git", async (string? path, Places places, CancellationToken ct) =>
        {
            Location folder = places.Parse(path);
            if (folder.FileSystem is not LocalFileSystem || await GitClient.StatusAsync(folder.Path, ct) is not { } status)
            {
                return Results.NoContent();
            }
            return Results.Ok(new
            {
                root = status.Root, branch = status.Branch, ahead = status.Ahead, behind = status.Behind, changed = status.ChangedCount,
                untracked = status.For(Path.TrimEndingDirectorySeparator(folder.Path), true) == GitState.Untracked, marks = Marks(status, folder.Path)
            });
        });

        api.MapGet("/git/branches", async (string? root, Places places, CancellationToken ct) =>
        {
            string repository = Root(places, root);
            Task<IReadOnlyList<GitBranch>> branches = GitClient.BranchesAsync(repository, ct);
            Task<bool> stash = GitClient.HasStashAsync(repository, ct);
            Task<bool> merging = GitClient.IsMergingAsync(repository, ct);
            Task<bool> rebasing = GitClient.IsRebasingAsync(repository, ct);
            return new { branches = await branches, stash = await stash, merging = await merging, rebasing = await rebasing };
        });

        api.MapGet("/git/merged", async (string? root, string? branch, Places places, CancellationToken ct) =>
        {
            string repository = Root(places, root);
            return new { merged = await GitClient.IsMergedAsync(repository, await FindBranchAsync(repository, branch, false, ct), ct) };
        });

        api.MapGet("/git/rebase", async (string? root, string? branch, bool? remote, Places places, CancellationToken ct) =>
        {
            string repository = Root(places, root);
            return new { pushed = await GitClient.RebaseRewritesPushedAsync(repository, await FindBranchAsync(repository, branch, remote == true, ct), ct) };
        });

        api.MapGet("/git/changes", async (string? root, Places places, CancellationToken ct) =>
        {
            string repository = Root(places, root);
            return new { bin = HasBin(repository), changes = (await StatusAsync(repository, ct)).Changes.Select(c => new { c.Path, c.OldPath, c.State }) };
        });

        api.MapGet("/git/log", async (string? root, Places places, CancellationToken ct) =>
            GitGraph.Layout(await GitClient.LogAsync(Root(places, root), HistoryLength, ct)));

        api.MapGet("/git/show", async (string? root, string? id, string? parent, Places places, CancellationToken ct) =>
        {
            string repository = Root(places, root);
            GitCommit commit = Commit(id, parent);
            return new { message = await GitClient.MessageAsync(repository, commit, ct), files = await GitClient.FilesAsync(repository, commit, ct) };
        });

        // Bez commitu rozdíl mezi posledním commitem a souborem na disku.
        api.MapGet("/git/diff", async (string? root, string path, string? old, string? id, string? parent, bool? space, Places places, CancellationToken ct) =>
        {
            string repository = Root(places, root);
            byte[]? before;
            byte[]? after;
            if (id == null)
            {
                GitChange change = (await FindChangesAsync(repository, [path], ct)).Chosen[0];
                before = await GitClient.CommittedAsync(repository, change.OldPath ?? change.Path, ct: ct);
                FileInfo current = new(Path.Combine(repository, change.Path.Replace('/', Path.DirectorySeparatorChar)));
                RequireSmall(current.Exists ? current.Length : 0);
                after = current.Exists ? await File.ReadAllBytesAsync(current.FullName, ct) : null;
            }
            else
            {
                GitCommit commit = Commit(id, parent);
                before = commit.Parents.Count == 0 ? null : await GitClient.CommittedAsync(repository, old ?? path, commit.Parents[0], ct);
                after = await GitClient.CommittedAsync(repository, path, commit.Id, ct);
            }
            RequireSmall(Math.Max(before?.Length ?? 0, after?.Length ?? 0));
            return await Comparisons.DiffAsync(before ?? [], after ?? [], space == true, ct);
        });

        // Rozdělaný zápis se zavřením stránky nepřeruší, jinak by v repozitáři zůstal zámek.
        api.MapPost("/git/commit", async (GitCommitRequest request, Places places) =>
        {
            string repository = Root(places, request.Root);
            string message = (request.Message ?? "").Trim();
            if (message == "")
            {
                throw new ExplorerException(L.T("Napiš, co se změnilo."));
            }
            (List<GitChange> chosen, bool all) = await FindChangesAsync(repository, request.Paths, CancellationToken.None);
            await GitClient.CommitAsync(repository, chosen, all, message);
            return Results.NoContent();
        });

        api.MapPost("/git/discard", async (GitDiscardRequest request, Places places) =>
        {
            string repository = Root(places, request.Root);
            // Bez výslovného souhlasu se nikdy nesmaže natrvalo.
            if (!request.Permanent && !HasBin(repository))
            {
                throw new ExplorerException(L.T("Tady koš není, položky jde smazat jen natrvalo."));
            }
            (List<GitChange> chosen, _) = await FindChangesAsync(repository, request.Paths, CancellationToken.None);
            await GitClient.DiscardAsync(repository, chosen, request.Permanent ? DeleteAsync : RecycleBin.SendAsync);
            return Results.NoContent();
        });

        api.MapPost("/git/run", async (GitRunRequest request, Places places, Jobs jobs, CancellationToken ct) =>
        {
            string repository = Root(places, request.Root);
            string name = (request.Branch ?? "").Trim();
            GitBranch? branch = request.Action is "switch" or "merge" or "rebase" or "delete" ? await FindBranchAsync(repository, name, request.Remote, ct) : null;
            (string Title, Func<CancellationToken, Task> Work) command = request.Action switch
            {
                "switch" => (L.F($"Přepínám na {name}"), stop => GitClient.SwitchAsync(repository, branch!, stop)),
                "merge" => (L.F($"Slučuji {name}"), stop => GitClient.MergeAsync(repository, branch!, stop)),
                "rebase" => (L.F($"Rebase na {name}"), stop => GitClient.RebaseAsync(repository, branch!, stop)),
                "rebaseContinue" => (L.T("Pokračuji v rebase"), stop => GitClient.ContinueRebaseAsync(repository, stop)),
                "rebaseAbort" => (L.T("Ruším rebase"), stop => GitClient.AbortRebaseAsync(repository, stop)),
                "delete" when !request.Remote => (L.F($"Mažu větev {name}"), stop => GitClient.DeleteBranchAsync(repository, branch!, stop)),
                "create" when name != "" => (L.T("Zakládám větev"), stop => GitClient.CreateBranchAsync(repository, name, stop)),
                "abort" => (L.T("Ruším slučování"), stop => GitClient.AbortMergeAsync(repository, stop)),
                "fetch" => (L.T("Zjišťuji novinky na serveru"), stop => GitClient.FetchAsync(repository, stop)),
                "pull" => (L.T("Stahuji ze serveru"), stop => GitClient.PullAsync(repository, stop)),
                "push" => (L.T("Odesílám na server"), stop => GitClient.PushAsync(repository, stop)),
                "stash" => (L.T("Odkládám změny"), stop => GitClient.StashAsync(repository, stop)),
                "pop" => (L.T("Vracím odložené změny"), stop => GitClient.StashPopAsync(repository, stop)),
                _ => throw new ExplorerException(L.T("Tenhle příkaz git na webu neumí."))
            };
            return new
            {
                id = jobs.Start(command.Title, async (_, _, stop) =>
                {
                    await command.Work(stop);
                    return new OperationResult(1, 0, []);
                }, LocalFileSystem.Instance)
            };
        });
    }

    /// <summary>Stav položek přímo v otevřené složce.</summary>
    private static Dictionary<string, GitState> Marks(GitSnapshot status, string folder)
    {
        Dictionary<string, GitState> marks = [];
        string start = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
        foreach (GitChange change in status.Changes)
        {
            string full = Path.Combine(status.Root, change.Path.Replace('/', Path.DirectorySeparatorChar));
            if (full.StartsWith(start, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)
                && full[start.Length..].Split(Path.DirectorySeparatorChar)[0] is { Length: > 0 } name)
            {
                marks.TryAdd(name, status.For(start + name, true));
            }
        }
        return marks;
    }

    private static string Root(Places places, string? path)
    {
        Location location = places.Parse(path);
        if (location.FileSystem is not LocalFileSystem || !Path.Exists(Path.Combine(location.Path, ".git")))
        {
            throw new ExplorerException(L.T("Tahle složka není v repozitáři Gitu."));
        }
        return location.Path;
    }

    private static async Task<GitSnapshot> StatusAsync(string root, CancellationToken ct)
    {
        return await GitClient.StatusAsync(root, ct) ?? throw new ExplorerException(L.T("Tahle složka není v repozitáři Gitu."));
    }

    private static async Task<(List<GitChange> Chosen, bool All)> FindChangesAsync(string root, string[]? paths, CancellationToken ct)
    {
        if (paths is not { Length: > 0 })
        {
            throw new ExplorerException(L.T("Není nic vybráno."));
        }
        List<GitChange> changes = (await StatusAsync(root, ct)).Changes;
        HashSet<string> wanted = [.. paths];
        List<GitChange> chosen = [.. changes.Where(c => wanted.Contains(c.Path))];
        if (chosen.Count != wanted.Count)
        {
            throw new ExplorerException(L.T("Soubory se mezitím změnily. Načti změny znovu."));
        }
        return (chosen, chosen.Count == changes.Count);
    }

    private static async Task<GitBranch> FindBranchAsync(string root, string? name, bool remote, CancellationToken ct)
    {
        return (await GitClient.BranchesAsync(root, ct)).FirstOrDefault(b => b.Name == name && b.Remote == remote)
            ?? throw new ExplorerException(L.F($"Větev „{name}“ už neexistuje."));
    }

    private static GitCommit Commit(string? id, string? parent)
    {
        if (!CommitId().IsMatch(id ?? "") || (parent != null && !CommitId().IsMatch(parent)))
        {
            throw new ExplorerException(L.T("Tohle není číslo commitu."));
        }
        return new GitCommit(id!, id![..7], parent == null ? [] : [parent], [], "", default, "");
    }

    private static bool HasBin(string root) => Places.HasRecycleBin(new Location(LocalFileSystem.Instance, root));

    private static void RequireSmall(long size)
    {
        if (size > DiffLimit)
        {
            throw new ExplorerException(L.T("Soubor je na porovnání tady moc velký."));
        }
    }

    private static async Task DeleteAsync(IReadOnlyCollection<string> paths)
    {
        foreach (string path in paths)
        {
            if (await LocalFileSystem.Instance.FindAsync(path) is { } entry)
            {
                await LocalFileSystem.Instance.DeleteAsync(entry);
            }
        }
    }

    [GeneratedRegex("^[0-9a-f]{40,64}\\z")]
    private static partial Regex CommitId();
}

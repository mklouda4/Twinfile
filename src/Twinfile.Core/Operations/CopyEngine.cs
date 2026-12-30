using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Localization;

namespace Twinfile.Core.Operations;

public sealed class CopyEngine(Func<FileEntry, FileEntry, CancellationToken, Task<ConflictDecision>> onConflict)
{
	/// <summary>Větší soubory se kopírují po jednom, disk vytíží i samotné.</summary>
	private const long LargeFile = 16777216L;

	private const int MaxThreads = 16;

	private sealed record Step(IFileSystem From, FileEntry Entry, IFileSystem To, string TargetPath);

	public static IReadOnlyList<CopyItem> Items(Location sourceDirectory, IEnumerable<FileEntry> entries, Location target)
	{
		return entries.Select((FileEntry e) => new CopyItem(sourceDirectory, e, target, e.Name)).ToList();
	}

	/// <summary>Leží některá z položek přímo v cílové složce?</summary>
	public static bool AnyInPlace(Location sourceDirectory, IEnumerable<FileEntry> entries, Location target)
	{
		return entries.Any(e => IsInPlace(sourceDirectory, e, target));
	}

	/// <summary>Jako Items, ale položky, které už v cílové složce leží, dostanou jméno „xxx - kopie“, „xxx - kopie (2)“…</summary>
	public static async Task<IReadOnlyList<CopyItem>> DuplicatesAsync(Location sourceDirectory, IEnumerable<FileEntry> entries, Location target, CancellationToken ct = default)
	{
		List<CopyItem> items = new List<CopyItem>();
		foreach (FileEntry entry in entries)
		{
			string name = IsInPlace(sourceDirectory, entry, target) ? await CopyNameAsync(entry, target, ct) : entry.Name;
			items.Add(new CopyItem(sourceDirectory, entry, target, name));
		}
		return items;
	}

	private static bool IsInPlace(Location source, FileEntry entry, Location target)
	{
		return IsSameStorage(source.FileSystem, target.FileSystem) && target.FileSystem.NameComparer.Equals(entry.Path, target.Child(entry.Name).Path);
	}

	private static bool IsSameStorage(IFileSystem a, IFileSystem b)
	{
		return a == b || a.StorageId == b.StorageId;
	}

	/// <summary>
	/// Dvě spojení na totéž úložiště nahradí jedním. Jinak by se nepoznalo, že zdroj a cíl jsou tentýž soubor,
	/// a přesun by ho přepsal sebou samým a pak smazal.
	/// </summary>
	private static CopyItem WithOneConnection(CopyItem item)
	{
		IFileSystem from = item.Source.FileSystem;
		IFileSystem to = item.TargetDirectory.FileSystem;
		return from != to && from.CanWrite == to.CanWrite && IsSameStorage(from, to) ? item with { Source = item.Source with { FileSystem = to } } : item;
	}

	private static async Task<string> CopyNameAsync(FileEntry entry, Location target, CancellationToken ct)
	{
		// U složky tečka ve jméně příponu neznamená.
		(string stem, string extension) = entry.IsDirectory ? (entry.Name, "") : SplitName(entry.Name);
		for (int i = 1; ; i++)
		{
			string name = stem + L.T(" - kopie") + (i == 1 ? "" : $" ({i})") + extension;
			if (await target.FileSystem.FindAsync(target.Child(name).Path, ct) is null)
			{
				return name;
			}
		}
	}

	/// <summary>Jméno a přípona. „.gitignore“ je celé jméno, ne přípona.</summary>
	private static (string Stem, string Extension) SplitName(string name)
	{
		string stem = Path.GetFileNameWithoutExtension(name);
		return stem == "" ? (name, "") : (stem, name[stem.Length..]);
	}

	public async Task<OperationResult> RunAsync(IReadOnlyList<CopyItem> items, bool move, IProgress<CopyProgress>? progress = null, CancellationToken ct = default(CancellationToken))
	{
		items = items.Select(WithOneConnection).ToList();
		List<OperationError> errors = new List<OperationError>();
		int skipped = 0;
		int filesDone = 0;
		List<IFileSystem> targets = items.Select((CopyItem i) => i.TargetDirectory.FileSystem).Distinct().ToList();
		IEnumerable<IFileSystem> second;
		if (!move)
		{
			IEnumerable<IFileSystem> enumerable = Array.Empty<IFileSystem>();
			second = enumerable;
		}
		else
		{
			second = items.Select((CopyItem i) => i.Source.FileSystem);
		}
		List<IFileSystem> systems = targets.Concat(second).Distinct().OrderBy((IFileSystem fs) => fs.Id, StringComparer.Ordinal)
			.ToList();
		Dictionary<IFileSystem, IWriteBatch> batches = new Dictionary<IFileSystem, IWriteBatch>();
		try
		{
			foreach (IFileSystem fs in systems)
			{
				Dictionary<IFileSystem, IWriteBatch> dictionary = batches;
				dictionary.Add(fs, await fs.BeginBatchAsync(ct));
			}
			List<Step> deleteLater = new List<Step>();
			List<Step> directories = new List<Step>();
			List<Step> files = new List<Step>();
			HashSet<string> failedSources = new HashSet<string>();
			foreach (CopyItem item in items)
			{
				ct.ThrowIfCancellationRequested();
				try
				{
					IFileSystem to = item.TargetDirectory.FileSystem;
					CheckName(to, item.TargetName);
					string target = to.Combine(item.TargetDirectory.Path, item.TargetName);
					if (item.Source.FileSystem == to)
					{
						if (to.NameComparer.Equals(item.Entry.Path, target))
						{
							throw new IOException(L.T("Zdroj a cíl jsou stejné."));
						}
						if (item.Entry.IsDirectory && IsInside(to, item.Entry.Path, target))
						{
							throw new IOException(L.T("Složku nejde zkopírovat do sebe samé."));
						}
						if (move && CanRename(item, target) && await to.FindAsync(target, ct) is null)
						{
							await to.RenameAsync(item.Entry, target, ct);
							filesDone++;
							continue;
						}
					}
					await PlanAsync(item.Source.FileSystem, item.Entry, to, target, directories, files, errors, failedSources, ct);
				}
				catch (Exception ex) when (IsExpected(ex, ct))
				{
					errors.Add(new OperationError(item.Entry.Path, ex.Message));
				}
			}
			long totalBytes = files.Sum((Step step) => step.Entry.Size);
			long bytesDone = 0L;
			Stopwatch clock = Stopwatch.StartNew();
			long lastReport = -1000L;
			List<string> badDirectories = new List<string>();
			Dictionary<(IFileSystem, string), string> resolved = new Dictionary<(IFileSystem, string), string>();
			foreach (Step d in directories)
			{
				ct.ThrowIfCancellationRequested();
				try
				{
					FileEntry? fileEntry = await d.To.FindAsync(d.TargetPath, ct);
					if (fileEntry is not null && !fileEntry.IsDirectory)
					{
						throw new IOException(L.T("V cíli je soubor se stejným jménem."));
					}
					if (fileEntry is not null && await IsSamePlaceAsync(d, fileEntry))
					{
						throw new IOException(L.T("Zdroj a cíl jsou stejné."));
					}
					if (fileEntry is null)
					{
						await d.To.CreateDirectoryAsync(d.TargetPath, ct);
					}
				}
				catch (Exception ex2) when (IsExpected(ex2, ct))
				{
					errors.Add(new OperationError(d.TargetPath, ex2.Message));
					failedSources.Add(d.Entry.Path);
					badDirectories.Add(d.TargetPath);
				}
			}
			ConflictChoice? forAll = null;
			Lock state = new Lock();
			// Na konflikty se odpovídá po jednom, i když se kopíruje souběžně.
			using SemaphoreSlim conflicts = new SemaphoreSlim(1, 1);
			List<IDisposable?> readers = items.Select(i => i.Source.FileSystem).Distinct().Select(fs => fs.BeginRead()).ToList();
			try
			{
				int threads = Threads(files);
				if (threads > 1)
				{
					ParallelOptions options = new ParallelOptions { MaxDegreeOfParallelism = threads, CancellationToken = ct };
					await Parallel.ForEachAsync(files.Where(f => f.Entry.Size < LargeFile), options, async (f, token) => await CopyFileAsync(f, token));
				}
				foreach (Step f in threads > 1 ? files.Where(f => f.Entry.Size >= LargeFile) : files)
				{
					await CopyFileAsync(f, ct);
				}
			}
			finally
			{
				foreach (IDisposable? reader in readers)
				{
					reader?.Dispose();
				}
			}
			HashSet<IFileSystem> sources = (move ? items.Select((CopyItem i) => i.Source.FileSystem).ToHashSet() : new HashSet<IFileSystem>());
			foreach (IFileSystem target in targets.Where((IFileSystem t) => !sources.Contains(t)))
			{
				await batches[target].CommitAsync(ct);
			}
			if (move)
			{
				foreach (Step d in deleteLater)
				{
					try
					{
						await d.From.DeleteAsync(d.Entry, ct);
					}
					catch (Exception ex4) when (IsExpected(ex4, ct))
					{
						errors.Add(new OperationError(d.Entry.Path, ex4.Message));
						failedSources.Add(d.Entry.Path);
					}
				}
				foreach (Step d2 in Enumerable.Reverse(directories))
				{
					if (failedSources.Any((string p) => d2.From.NameComparer.Equals(p, d2.Entry.Path) || IsInside(d2.From, d2.Entry.Path, p)))
					{
						continue;
					}
					try
					{
						if (!(d2.From is LocalFileSystem))
						{
							// DeleteAsync maže i s obsahem, takže by vzal i to, co ve složce přibylo během přesunu.
							// V dávce (ZIP) se obsah měnit nemůže a výpis by ještě ukazoval přesunuté soubory.
							if (batches[d2.From] is NoBatch && (await d2.From.ListAsync(d2.Entry.Path, ct)).Count > 0)
							{
								throw new IOException(L.T("Složka se během přesunu změnila, proto ve zdroji zůstala."));
							}
							await d2.From.DeleteAsync(d2.Entry, ct);
						}
						else
						{
							LocalFileSystem.DeleteEmptyDirectory(d2.Entry.Path);
						}
					}
					catch (Exception ex5) when (IsExpected(ex5, ct))
					{
						errors.Add(new OperationError(d2.Entry.Path, ex5.Message));
						failedSources.Add(d2.Entry.Path);
					}
				}
			}
			foreach (IFileSystem source in systems.Where(sources.Contains))
			{
				await batches[source].CommitAsync(ct);
			}
			Report("", force: true);
			async Task CopyFileAsync(Step f, CancellationToken token)
			{
				token.ThrowIfCancellationRequested();
				Report(f.Entry.Path, force: f.Entry.Size >= LargeFile);
				long counted = 0L;
				try
				{
					if (badDirectories.Any((string b) => IsInside(f.To, b, f.TargetPath)))
					{
						throw new IOException(L.T("Cílovou složku se nepodařilo vytvořit."));
					}
					for (int attempt = 1; ; attempt++)
					{
						(string? target, bool replace) = await ChooseTargetAsync(f, token);
						if (target == null)
						{
							lock (state)
							{
								skipped++;
								failedSources.Add(f.Entry.Path);
							}
							return;
						}
						try
						{
							await TransferAsync(target, replace);
							break;
						}
						catch (IOException ex) when (!replace && attempt < 5 && f.To is LocalFileSystem && NativeCopy.AlreadyExists(ex))
						{
							// Cíl mezitím vznikl, takže je to obyčejný konflikt.
						}
					}
					if (move && !MustWait(f))
					{
						await f.From.DeleteAsync(f.Entry, token);
					}
					lock (state)
					{
						if (move && MustWait(f))
						{
							deleteLater.Add(f);
						}
						filesDone++;
					}
				}
				catch (Exception ex) when (IsExpected(ex, token))
				{
					lock (state)
					{
						errors.Add(new OperationError(f.Entry.Path, ex.Message));
						failedSources.Add(f.Entry.Path);
					}
				}
				finally
				{
					Count(f.Entry.Size);
				}
				async Task TransferAsync(string target, bool replace)
				{
					if (OperatingSystem.IsWindows() && f.From is LocalFileSystem && f.To is LocalFileSystem)
					{
						Action<long>? onProgress = f.Entry.Size < 1048576 ? null : Count;
						await LocalFileSystem.CopyFileAsync(f.Entry.Path, target, replace, onProgress, token);
						return;
					}
					long read = 0L;
					await using Stream source = await f.From.OpenReadAsync(f.Entry.Path, token);
					await using CountingStream counting = new CountingStream(source, (int n) => Count(read += n));
					if (f.To is LocalFileSystem local && !replace)
					{
						await local.WriteNewAsync(target, counting, f.Entry.ModifiedUtc, token);
					}
					else
					{
						await f.To.WriteAsync(target, counting, f.Entry.ModifiedUtc, token);
					}
					if (f.To is LocalFileSystem)
					{
						LocalFileSystem.CopyDownloadMark(f.From, target, f.Entry.ModifiedUtc);
					}
				}
				void Count(long done)
				{
					lock (state)
					{
						bytesDone += done - counted;
						counted = done;
					}
					Report(f.Entry.Path, force: false);
				}
			}
			// Cílová cesta a jestli se má přepsat; null znamená přeskočit.
			async Task<(string? Target, bool Replace)> ChooseTargetAsync(Step f, CancellationToken token)
			{
				if (await f.To.FindAsync(f.TargetPath, token) is not { } existing)
				{
					return (f.TargetPath, false);
				}
				if (existing.IsDirectory)
				{
					throw new IOException(L.T("V cíli je složka se stejným jménem."));
				}
				await conflicts.WaitAsync(token);
				try
				{
					if (await IsSamePlaceAsync(f, existing))
					{
						throw new IOException(L.T("Zdroj a cíl jsou stejné."));
					}
					ConflictChoice choice;
					if (forAll is { } known)
					{
						choice = known;
					}
					else
					{
						ConflictDecision decision = await onConflict(f.Entry, existing, token);
						choice = decision.Choice;
						if (decision.ApplyToAll)
						{
							forAll = choice;
						}
					}
					return choice switch
					{
						ConflictChoice.Cancel => throw new OperationCanceledException(),
						ConflictChoice.Skip => (null, false),
						ConflictChoice.OverwriteOlder when existing.ModifiedUtc >= f.Entry.ModifiedUtc => (null, false),
						ConflictChoice.KeepBoth => (await FreeNameAsync(f.To, f.TargetPath, token), false),
						_ => (f.TargetPath, true)
					};
				}
				finally
				{
					conflicts.Release();
				}
			}
			// Dvě různé cesty můžou přes odkaz vést na tutéž položku. Přesun by ji přepsal sebou samou a pak smazal.
			async Task<bool> IsSamePlaceAsync(Step step, FileEntry existing)
			{
				string? sourceParent = step.From.GetParent(step.Entry.Path);
				string? targetParent = step.To.GetParent(step.TargetPath);
				if (step.From != step.To || sourceParent == null || targetParent == null || !step.To.NameComparer.Equals(step.Entry.Name, existing.Name))
				{
					return false;
				}
				return step.To.NameComparer.Equals(await ResolveAsync(step.From, sourceParent), await ResolveAsync(step.To, targetParent));
			}
			async Task<string> ResolveAsync(IFileSystem fs, string directory)
			{
				if (!resolved.TryGetValue((fs, directory), out string? path))
				{
					path = await fs.ResolveDirectoryAsync(directory, ct);
					resolved[(fs, directory)] = path;
				}
				return path;
			}
			void Report(string name, bool force)
			{
				if (progress == null)
				{
					return;
				}
				lock (state)
				{
					if (!force && clock.ElapsedMilliseconds - lastReport < 100)
					{
						return;
					}
					lastReport = clock.ElapsedMilliseconds;
					progress.Report(new CopyProgress(name, bytesDone, totalBytes, filesDone, files.Count, (double)bytesDone / Math.Max(clock.Elapsed.TotalSeconds, 0.001)));
				}
			}
		}
		finally
		{
			foreach (IWriteBatch value in batches.Values)
			{
				await value.DisposeAsync();
			}
		}
		return new OperationResult(filesDone, skipped, errors);
		// Zdroj se smaže až po zápisu cílového archivu. Ze zdrojového archivu se maže až po kopírování, protože to běží
		// souběžně a otevřený ZIP snese jen jednu změnu naráz.
		bool MustWait(Step step)
		{
			return step.From != step.To && (batches[step.To] is not NoBatch || batches[step.From] is not NoBatch);
		}
	}

	/// <summary>Souběžně jen na disk bez pohyblivých hlav. Na server a do archivu jde zapisovat jen po jednom.</summary>
	private static int Threads(List<Step> files)
	{
		if (files.Count < 2 || files.Any(f => f.To is not LocalFileSystem || !f.From.ReadsInParallel))
		{
			return 1;
		}
		// Archiv může mít soubory lišící se jen velikostí písmen; ty musí jít po sobě, aby se druhý zeptal na přepsání.
		if (files.Select(f => f.TargetPath).Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Count)
		{
			return 1;
		}
		IEnumerable<string> paths = files.Select(f => f.TargetPath).Concat(files.Where(f => f.From is LocalFileSystem).Select(f => f.Entry.Path));
		return paths.Select(p => Path.GetPathRoot(p) ?? "").Distinct(StringComparer.OrdinalIgnoreCase).Any(NativeCopy.IsSpinning) ? 1 : MaxThreads;
	}

	private static async Task PlanAsync(IFileSystem from, FileEntry entry, IFileSystem to, string target, List<Step> directories, List<Step> files, List<OperationError> errors, HashSet<string> failed, CancellationToken ct)
	{
		if (!entry.IsDirectory)
		{
			files.Add(new Step(from, entry, to, target));
			return;
		}
		if (entry.IsLink)
		{
			errors.Add(new OperationError(entry.Path, L.T("Odkaz na složku se nekopíruje.")));
			failed.Add(entry.Path);
			return;
		}
		directories.Add(new Step(from, entry, to, target));
		IReadOnlyList<FileEntry> entries;
		try
		{
			entries = await from.ListAsync(entry.Path, ct);
		}
		catch (Exception e) when (IsExpected(e, ct))
		{
			errors.Add(new OperationError(entry.Path, e.Message));
			failed.Add(entry.Path);
			return;
		}
		foreach (FileEntry child in entries)
		{
			try
			{
				CheckName(to, child.Name);
			}
			catch (IOException ex)
			{
				errors.Add(new OperationError(child.Path, ex.Message));
				failed.Add(child.Path);
				continue;
			}
			await PlanAsync(from, child, to, to.Combine(target, child.Name), directories, files, errors, failed, ct);
		}
	}

	private static bool CanRename(CopyItem item, string target)
	{
		if (item.Source.FileSystem is LocalFileSystem)
		{
			if (string.Equals(Path.GetPathRoot(item.Entry.Path), Path.GetPathRoot(target), StringComparison.OrdinalIgnoreCase))
			{
				if (item.Entry.IsDirectory && !OperatingSystem.IsWindows())
				{
					return SameVolume(item.Entry.Path, target);
				}
				return true;
			}
			return false;
		}
		return true;
	}

	private static bool SameVolume(string a, string b)
	{
		return Mount(a) == Mount(b);
		static string Mount(string p)
		{
			return (from d in DriveInfo.GetDrives()
				select d.RootDirectory.FullName into r
				where p == r || p.StartsWith(r.TrimEnd('/') + "/", StringComparison.Ordinal)
				orderby r.Length descending
				select r).FirstOrDefault() ?? "/";
		}
	}

	public static void CheckName(IFileSystem target, string name)
	{
		if (name is "" or "." or ".." || name.Contains('/') || (target is LocalFileSystem && name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) || (target is LocalFileSystem && OperatingSystem.IsWindows() && (name.EndsWith('.') || name.EndsWith(' '))))
		{
			throw new IOException(L.F($"Jméno „{name}“ v cíli nejde použít."));
		}
	}

	internal static bool IsInside(IFileSystem fs, string directory, string path)
	{
		for (string? parent = fs.GetParent(path); parent != null; parent = fs.GetParent(parent))
		{
			if (fs.NameComparer.Equals(parent, directory))
			{
				return true;
			}
			if (parent == fs.GetParent(parent))
			{
				break;
			}
		}
		return false;
	}

	public static async Task<string> FreeNameAsync(IFileSystem fs, string path, CancellationToken ct)
	{
		string parent = fs.GetParent(path)!;
		string name = path[(path.LastIndexOfAny(['/', fs is LocalFileSystem ? Path.DirectorySeparatorChar : '/']) + 1)..];
		(string stem, string extension) = SplitName(name);
		for (int i = 2; ; i++)
		{
			string candidate = fs.Combine(parent, $"{stem} ({i}){extension}");
			if (await fs.FindAsync(candidate, ct) is null)
			{
				return candidate;
			}
		}
	}

	public static bool IsExpected(Exception e, CancellationToken ct)
	{
		return e is not OperationCanceledException && !ct.IsCancellationRequested;
	}
}

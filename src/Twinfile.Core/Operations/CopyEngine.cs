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

	public async Task<OperationResult> RunAsync(IReadOnlyList<CopyItem> items, bool move, IProgress<CopyProgress>? progress = null, CancellationToken ct = default(CancellationToken))
	{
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
			foreach (IFileSystem item2 in systems)
			{
				Dictionary<IFileSystem, IWriteBatch> dictionary = batches;
				IFileSystem key = item2;
				dictionary.Add(key, await item2.BeginBatchAsync(ct));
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
					IFileSystem key = item.TargetDirectory.FileSystem;
					CheckName(key, item.TargetName);
					string target = key.Combine(item.TargetDirectory.Path, item.TargetName);
					if (item.Source.FileSystem != key)
					{
						goto IL_05ec;
					}
					if (key.NameComparer.Equals(item.Entry.Path, target))
					{
						throw new IOException(L.T("Zdroj a cíl jsou stejné."));
					}
					if (item.Entry.IsDirectory && IsInside(key, item.Entry.Path, target))
					{
						throw new IOException(L.T("Složku nejde zkopírovat do sebe samé."));
					}
					bool flag = move && CanRename(item, target);
					if (flag)
					{
						flag = (object)(await key.FindAsync(target, ct)) == null;
					}
					if (!flag)
					{
						goto IL_05ec;
					}
					await key.RenameAsync(item.Entry, target, ct);
					int num = filesDone;
					filesDone = num + 1;
					continue;
					IL_05ec:
					await PlanAsync(item.Source.FileSystem, item.Entry, key, target, directories, files, errors, failedSources, ct);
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
					FileEntry fileEntry = await d.To.FindAsync(d.TargetPath, ct);
					if ((object)fileEntry != null && !fileEntry.IsDirectory)
					{
						throw new IOException(L.T("V cíli je soubor se stejným jménem."));
					}
					if ((object)fileEntry != null && await IsSamePlaceAsync(d, fileEntry))
					{
						throw new IOException(L.T("Zdroj a cíl jsou stejné."));
					}
					if ((object)fileEntry == null)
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
			foreach (IFileSystem item3 in targets.Where((IFileSystem t) => !sources.Contains(t)))
			{
				await batches[item3].CommitAsync(ct);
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
							Directory.Delete(d2.Entry.Path, recursive: false);
						}
					}
					catch (Exception ex5) when (IsExpected(ex5, ct))
					{
						errors.Add(new OperationError(d2.Entry.Path, ex5.Message));
						failedSources.Add(d2.Entry.Path);
					}
				}
			}
			foreach (IFileSystem item4 in systems.Where(sources.Contains))
			{
				await batches[item4].CommitAsync(ct);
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
		bool MustWait(Step step)
		{
			if (!(batches[step.To] is NoBatch))
			{
				return step.From != step.To;
			}
			return false;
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
		IReadOnlyList<FileEntry> readOnlyList;
		try
		{
			readOnlyList = await from.ListAsync(entry.Path, ct);
		}
		catch (Exception ex) when (IsExpected(ex, ct))
		{
			errors.Add(new OperationError(entry.Path, ex.Message));
			failed.Add(entry.Path);
			return;
		}
		foreach (FileEntry item in readOnlyList)
		{
			try
			{
				CheckName(to, item.Name);
			}
			catch (IOException ex2)
			{
				errors.Add(new OperationError(item.Path, ex2.Message));
				failed.Add(item.Path);
				continue;
			}
			await PlanAsync(from, item, to, to.Combine(target, item.Name), directories, files, errors, failed, ct);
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
		bool flag = (((name != null && name.Length == 0) || name == "." || name == "..") ? true : false);
		if (flag || name.Contains('/') || (target is LocalFileSystem && name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) || (target is LocalFileSystem && OperatingSystem.IsWindows() && (name.EndsWith('.') || name.EndsWith(' '))))
		{
			throw new IOException(L.F($"Jméno „{name}“ v cíli nejde použít."));
		}
	}

	internal static bool IsInside(IFileSystem fs, string directory, string path)
	{
		for (string parent = fs.GetParent(path); parent != null; parent = fs.GetParent(parent))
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

	private static async Task<string> FreeNameAsync(IFileSystem fs, string path, CancellationToken ct)
	{
		string parent = fs.GetParent(path);
		string text = path;
		int num = path.LastIndexOfAny(new char[2]
		{
			'/',
			(fs is LocalFileSystem) ? Path.DirectorySeparatorChar : '/'
		}) + 1;
		string text2 = text.Substring(num, text.Length - num);
		string extension = Path.GetExtension(text2);
		text = text2;
		num = extension.Length;
		string stem = text.Substring(0, text.Length - num);
		int i = 2;
		string candidate;
		while (true)
		{
			candidate = fs.Combine(parent, $"{stem} ({i}){extension}");
			if ((object)(await fs.FindAsync(candidate, ct)) == null)
			{
				break;
			}
			i++;
		}
		return candidate;
	}

	internal static bool IsExpected(Exception e, CancellationToken ct)
	{
		if (!(e is OperationCanceledException))
		{
			return !ct.IsCancellationRequested;
		}
		return false;
	}
}

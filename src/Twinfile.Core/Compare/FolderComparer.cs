using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Localization;
using Twinfile.Core.Operations;

namespace Twinfile.Core.Compare;

public sealed class FolderComparer
{
	public static async Task<IReadOnlyList<CompareItem>> CompareAsync(Location left, Location right, CompareOptions options, IProgress<string>? progress = null, CancellationToken ct = default(CancellationToken))
	{
		List<CompareItem> result = new List<CompareItem>();
		List<int> pending = new List<int>();
		await WalkAsync(left, right, "", options, result, pending, progress, ct);
		bool bothLocal = left.FileSystem is LocalFileSystem && right.FileSystem is LocalFileSystem;
		ParallelOptions parallelOptions = new ParallelOptions
		{
			CancellationToken = ct,
			MaxDegreeOfParallelism = bothLocal ? Math.Clamp(Environment.ProcessorCount, 2, 6) : 1
		};
		await Parallel.ForEachAsync(pending, parallelOptions, async (int index, CancellationToken token) =>
		{
			CompareItem item = result[index];
			progress?.Report(item.RelativePath);
			try
			{
				result[index] = item with
				{
					State = await CompareFilesAsync(left.FileSystem, item.Left!, right.FileSystem, item.Right!, options, token)
				};
			}
			catch (Exception ex) when (CopyEngine.IsExpected(ex, token))
			{
				result[index] = item with
				{
					State = CompareState.Error,
					Note = ex.Message
				};
			}
		});
		return result;
	}

	private static async Task WalkAsync(Location left, Location right, string prefix, CompareOptions options, List<CompareItem> result, List<int> pending, IProgress<string>? progress, CancellationToken ct)
	{
		ct.ThrowIfCancellationRequested();
		progress?.Report(prefix);
		Task<IReadOnlyList<FileEntry>> leftTask = left.FileSystem.ListAsync(left.Path, ct);
		Task<IReadOnlyList<FileEntry>> rightTask = right.FileSystem.ListAsync(right.Path, ct);
		await Task.WhenAll(leftTask, rightTask);
		Dictionary<string, List<FileEntry>> rightByName = new Dictionary<string, List<FileEntry>>((left.FileSystem.NameComparer == StringComparer.Ordinal && right.FileSystem.NameComparer == StringComparer.Ordinal) ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
		foreach (FileEntry entry in rightTask.Result)
		{
			if (!rightByName.TryGetValue(entry.Name, out var sameName))
			{
				sameName = (rightByName[entry.Name] = new List<FileEntry>());
			}
			sameName.Add(entry);
		}
		List<(FileEntry? Left, FileEntry? Right)> pairs = [];
		foreach (FileEntry l in leftTask.Result)
		{
			FileEntry? match = null;
			if (rightByName.TryGetValue(l.Name, out var candidates))
			{
				match = candidates.FirstOrDefault((FileEntry r) => r.Name == l.Name) ?? candidates[0];
				candidates.Remove(match);
				if (candidates.Count == 0)
				{
					rightByName.Remove(l.Name);
				}
			}
			pairs.Add((l, match));
		}
		pairs.AddRange(rightByName.Values.SelectMany(v => v).Select(r => ((FileEntry?)null, (FileEntry?)r)));
		if (!options.IncludeHidden)
		{
			// Skrytý soubor, který má na druhé straně viditelný protějšek, zůstane. Jinak by se mlčky přepsal.
			pairs.RemoveAll(p => p.Left is null or { IsHidden: true } && p.Right is null or { IsHidden: true });
		}
		if (prefix == "")
		{
			IReadOnlySet<string>? only = options.Only;
			if (only != null)
			{
				pairs.RemoveAll(p => !only.Contains((p.Left ?? p.Right)!.Name) && (p.Right is null || !only.Contains(p.Right.Name)));
			}
		}
		foreach (var pair in pairs.OrderByDescending(p => (p.Left ?? p.Right)!.IsDirectory).ThenBy(p => (p.Left ?? p.Right)!.Name, StringComparer.CurrentCultureIgnoreCase))
		{
			var (leftEntry, rightEntry) = pair;
			string path = prefix + (leftEntry ?? rightEntry)!.Name;
			if (leftEntry is null)
			{
				result.Add(Item(CompareState.RightOnly));
			}
			else if (rightEntry is null)
			{
				result.Add(Item(CompareState.LeftOnly));
			}
			else if (leftEntry.IsDirectory != rightEntry.IsDirectory)
			{
				result.Add(Item(CompareState.Error, L.T("Na jedné straně je soubor a na druhé složka.")));
			}
			else if (leftEntry.IsDirectory)
			{
				if (options.Recursive && (leftEntry.IsLink || rightEntry.IsLink))
				{
					result.Add(Item(CompareState.Error, L.T("Odkaz na složku se neporovnává.")));
				}
				else if (options.Recursive)
				{
					try
					{
						await WalkAsync(left with
						{
							Path = leftEntry.Path
						}, right with
						{
							Path = rightEntry.Path
						}, path + "/", options, result, pending, progress, ct);
					}
					catch (Exception ex) when (CopyEngine.IsExpected(ex, ct))
					{
						result.Add(Item(CompareState.Error, ex.Message));
					}
				}
			}
			else if (options.ByContent && leftEntry.Size == rightEntry.Size)
			{
				pending.Add(result.Count);
				result.Add(Item(CompareState.Different));
			}
			else
			{
				try
				{
					result.Add(Item(await CompareFilesAsync(left.FileSystem, leftEntry, right.FileSystem, rightEntry, options, ct)));
				}
				catch (Exception ex2) when (CopyEngine.IsExpected(ex2, ct))
				{
					result.Add(Item(CompareState.Error, ex2.Message));
				}
			}
			CompareItem Item(CompareState state, string? note = null)
			{
				return new CompareItem(path, leftEntry, rightEntry, left.Path, right.Path, state, note);
			}
		}
	}

	private static async Task<CompareState> CompareFilesAsync(IFileSystem leftFs, FileEntry l, IFileSystem rightFs, FileEntry r, CompareOptions options, CancellationToken ct)
	{
		bool timeIsReliable = !options.IgnoreTime && leftFs.PreservesTimestamps && rightFs.PreservesTimestamps;
		TimeSpan difference = l.ModifiedUtc - r.ModifiedUtc;
		bool sameTime = difference.Duration() <= options.TimeTolerance;
		if (l.Size == r.Size)
		{
			if (options.ByContent)
			{
				if (await SameContentAsync(leftFs, l, rightFs, r, ct))
				{
					return CompareState.Same;
				}
			}
			else if (sameTime || !timeIsReliable)
			{
				return CompareState.Same;
			}
		}
		if (!timeIsReliable | sameTime)
		{
			return CompareState.Different;
		}
		return (difference > TimeSpan.Zero) ? CompareState.LeftNewer : CompareState.RightNewer;
	}

	public static async Task<bool> SameContentAsync(IFileSystem leftFs, FileEntry l, IFileSystem rightFs, FileEntry r, CancellationToken ct)
	{
		return !(await FirstDifferenceAsync(leftFs, l, rightFs, r, ct)).HasValue;
	}

	public static async Task<long?> FirstDifferenceAsync(IFileSystem leftFs, FileEntry l, IFileSystem rightFs, FileEntry r, CancellationToken ct)
	{
		await using Stream a = await leftFs.OpenReadAsync(l.Path, ct);
		await using Stream b = await rightFs.OpenReadAsync(r.Path, ct);
		int size = (int)Math.Clamp(Math.Max(l.Size, r.Size) + 1, 1024L, 262144L);
		byte[] bufferA = new byte[size];
		byte[] bufferB = new byte[size];
		long position = 0L;
		while (true)
		{
			Task<int> readA = a.ReadAtLeastAsync(bufferA, bufferA.Length, throwOnEndOfStream: false, ct).AsTask();
			Task<int> readB = b.ReadAtLeastAsync(bufferB, bufferB.Length, throwOnEndOfStream: false, ct).AsTask();
			await Task.WhenAll(readA, readB);
			int same = bufferA.AsSpan(0, readA.Result).CommonPrefixLength(bufferB.AsSpan(0, readB.Result));
			if (same < Math.Max(readA.Result, readB.Result))
			{
				return position + same;
			}
			if (readA.Result == 0)
			{
				return null;
			}
			position += same;
		}
	}
}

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
		bool flag = left.FileSystem is LocalFileSystem && right.FileSystem is LocalFileSystem;
		ParallelOptions parallelOptions = new ParallelOptions
		{
			CancellationToken = ct,
			MaxDegreeOfParallelism = ((!flag) ? 1 : Math.Clamp(Environment.ProcessorCount, 2, 6))
		};
		await Parallel.ForEachAsync(pending, parallelOptions, async (int index, CancellationToken token) =>
		{
			CompareItem item = result[index];
			progress?.Report(item.RelativePath);
			try
			{
				List<CompareItem> list = result;
				list[index] = item with
				{
					State = await CompareFilesAsync(left.FileSystem, item.Left, right.FileSystem, item.Right, options, token)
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
		Task<IReadOnlyList<FileEntry>>[] buffer = new Task<IReadOnlyList<FileEntry>>[2];
		buffer[0] = leftTask;
		buffer[1] = rightTask;
		await Task.WhenAll<IReadOnlyList<FileEntry>>(buffer);
		Dictionary<string, List<FileEntry>> dictionary = new Dictionary<string, List<FileEntry>>((left.FileSystem.NameComparer == StringComparer.Ordinal && right.FileSystem.NameComparer == StringComparer.Ordinal) ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
		foreach (FileEntry item in rightTask.Result.Where((FileEntry e) => options.IncludeHidden || !e.IsHidden))
		{
			if (!dictionary.TryGetValue(item.Name, out var value))
			{
				value = (dictionary[item.Name] = new List<FileEntry>());
			}
			value.Add(item);
		}
		List<(FileEntry, FileEntry)> list2 = new List<(FileEntry, FileEntry)>();
		foreach (FileEntry l in leftTask.Result.Where((FileEntry e) => options.IncludeHidden || !e.IsHidden))
		{
			FileEntry fileEntry = null;
			if (dictionary.TryGetValue(l.Name, out var value2))
			{
				fileEntry = value2.FirstOrDefault((FileEntry r) => r.Name == l.Name) ?? value2[0];
				value2.Remove(fileEntry);
				if (value2.Count == 0)
				{
					dictionary.Remove(l.Name);
				}
			}
			list2.Add((l, fileEntry));
		}
		list2.AddRange(from r in dictionary.Values.SelectMany((List<FileEntry> v) => v)
			select ((FileEntry, FileEntry))(null, r));
		if (prefix == "")
		{
			IReadOnlySet<string> only = options.Only;
			if (only != null)
			{
				list2.RemoveAll(((FileEntry? L, FileEntry? R) p) => ((object)p.L == null || !only.Contains(p.L.Name)) && ((object)p.R == null || !only.Contains(p.R.Name)));
			}
		}
		foreach (var item2 in list2.OrderByDescending(((FileEntry L, FileEntry R) p) => (p.L ?? p.R).IsDirectory).ThenBy(((FileEntry L, FileEntry R) p) => (p.L ?? p.R).Name, StringComparer.CurrentCultureIgnoreCase))
		{
			FileEntry? l2 = item2.Item1;
			FileEntry? r2 = item2.Item2;
			string path = prefix + (l2 ?? r2).Name;
			if ((object)l2 == null)
			{
				result.Add(Item(CompareState.RightOnly));
			}
			else if ((object)r2 == null)
			{
				result.Add(Item(CompareState.LeftOnly));
			}
			else if (l2.IsDirectory != r2.IsDirectory)
			{
				result.Add(Item(CompareState.Error, L.T("Na jedné straně je soubor a na druhé složka.")));
			}
			else if (l2.IsDirectory)
			{
				if (options.Recursive && !l2.IsLink && !r2.IsLink)
				{
					try
					{
						await WalkAsync(left with
						{
							Path = l2.Path
						}, right with
						{
							Path = r2.Path
						}, path + "/", options, result, pending, progress, ct);
					}
					catch (Exception ex) when (CopyEngine.IsExpected(ex, ct))
					{
						result.Add(Item(CompareState.Error, ex.Message));
					}
				}
			}
			else if (options.ByContent && l2.Size == r2.Size)
			{
				pending.Add(result.Count);
				result.Add(Item(CompareState.Different));
			}
			else
			{
				try
				{
					result.Add(Item(await CompareFilesAsync(left.FileSystem, l2, right.FileSystem, r2, options, ct)));
				}
				catch (Exception ex2) when (CopyEngine.IsExpected(ex2, ct))
				{
					result.Add(Item(CompareState.Error, ex2.Message));
				}
			}
			CompareItem Item(CompareState state, string? note = null)
			{
				return new CompareItem(path, l2, r2, left.Path, right.Path, state, note);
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
		long? result;
		await using (Stream a = await leftFs.OpenReadAsync(l.Path, ct))
		{
			long? num3;
			await using (Stream b = await rightFs.OpenReadAsync(r.Path, ct))
			{
				int num = (int)Math.Clamp(Math.Max(l.Size, r.Size) + 1, 1024L, 262144L);
				byte[] bufferA = new byte[num];
				byte[] bufferB = new byte[num];
				long position = 0L;
				while (true)
				{
					Task<int> readA = a.ReadAtLeastAsync(bufferA, bufferA.Length, throwOnEndOfStream: false, ct).AsTask();
					Task<int> readB = b.ReadAtLeastAsync(bufferB, bufferB.Length, throwOnEndOfStream: false, ct).AsTask();
					Task<int>[] buffer = new Task<int>[2];
					buffer[0] = readA;
					buffer[1] = readB;
					await Task.WhenAll<int>(buffer);
					int num2 = ((ReadOnlySpan<byte>)bufferA.AsSpan(0, readA.Result)).CommonPrefixLength((ReadOnlySpan<byte>)bufferB.AsSpan(0, readB.Result));
					if (num2 < Math.Max(readA.Result, readB.Result))
					{
						num3 = position + num2;
						break;
					}
					if (readA.Result == 0)
					{
						num3 = null;
						break;
					}
					position += num2;
				}
			}
			result = num3;
		}
		return result;
	}
}

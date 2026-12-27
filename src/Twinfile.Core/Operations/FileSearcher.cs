using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Viewing;

namespace Twinfile.Core.Operations;

public static class FileSearcher
{
	public static async Task<SearchSummary> RunAsync(Location root, SearchOptions options, Action<SearchHit> onHit, Func<FileEntry, CancellationToken, Task<string>> download, IProgress<string>? progress = null, CancellationToken ct = default(CancellationToken))
	{
		string[] masks = options.Names.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		IFileSystem fs = root.FileSystem;
		List<OperationError> errors = new List<OperationError>();
		int scanned = 0;
		CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
		Channel<(FileEntry Entry, string Directory)> files;
		try
		{
			files = Channel.CreateBounded<(FileEntry, string)>(4096);
			List<Task> workers = (from _ in Enumerable.Range(0, (!(options.Text == "")) ? ((!(fs is LocalFileSystem)) ? 1 : Math.Clamp(Environment.ProcessorCount, 2, 8)) : 0)
				select Task.Run((Func<Task?>)ReadAsync, CancellationToken.None)).ToList();
			try
			{
				await Task.Run((Func<Task?>)WalkAsync, CancellationToken.None);
				files.Writer.Complete();
				await Task.WhenAll(workers);
			}
			catch
			{
				stop.Cancel();
				files.Writer.TryComplete();
				await Task.WhenAll(workers).ContinueWith((Task _) =>
				{
				}, TaskScheduler.Default);
				throw;
			}
			return new SearchSummary(scanned, errors);
		}
		finally
		{
			if (stop != null)
			{
				((IDisposable)stop).Dispose();
			}
		}
		void Fail(string path, Exception e)
		{
			lock (errors)
			{
				if (errors.Count < 1000)
				{
					errors.Add(new OperationError(path, e.Message));
				}
			}
		}
		bool NameMatches(string name)
		{
			if (masks.Length != 0)
			{
				return masks.Any((string m) => (m.IndexOfAny(new char[2] { '*', '?' }) < 0) ? name.Contains(m, StringComparison.OrdinalIgnoreCase) : FileSystemName.MatchesSimpleExpression(m, name));
			}
			return true;
		}
		async Task ReadAsync()
		{
			await foreach ((FileEntry entry, string directory) in files.Reader.ReadAllAsync(stop.Token))
			{
				string? temporary = null;
				try
				{
					string path = entry.Path;
					if (!(fs is LocalFileSystem))
					{
						path = temporary = await download(entry, stop.Token);
					}
					using LargeFile largeFile = new LargeFile(path);
					if (largeFile.Find(options.Text, 0L, options.MatchCase, null, stop.Token) is { } found)
					{
						onHit(new SearchHit(entry, directory, largeFile.ReadLines(largeFile.AlignToLine(found), 1)[0].Text.Trim()));
					}
				}
				catch (Exception e) when (CopyEngine.IsExpected(e, stop.Token))
				{
					Fail(entry.Path, e);
				}
				finally
				{
					if (temporary != null)
					{
						File.Delete(temporary);
					}
				}
			}
		}
		async Task WalkAsync()
		{
			Stack<string> pending = new Stack<string>(new string[] { root.Path });
			while (pending.TryPop(out string? directory))
			{
				stop.Token.ThrowIfCancellationRequested();
				progress?.Report(directory);
				IReadOnlyList<FileEntry> entries;
				try
				{
					entries = await fs.ListAsync(directory, stop.Token);
				}
				catch (Exception e) when (CopyEngine.IsExpected(e, stop.Token))
				{
					Fail(directory, e);
					continue;
				}
				foreach (FileEntry entry in entries)
				{
					if (!entry.IsHidden || options.IncludeHidden)
					{
						if (entry.IsDirectory && options.Recursive && !entry.IsLink)
						{
							pending.Push(entry.Path);
						}
						Interlocked.Increment(ref scanned);
						if (NameMatches(entry.Name))
						{
							if (options.Text == "")
							{
								onHit(new SearchHit(entry, directory, null));
							}
							else if (!entry.IsDirectory)
							{
								await files.Writer.WriteAsync((entry, directory), stop.Token);
							}
						}
					}
				}
			}
		}
	}
}

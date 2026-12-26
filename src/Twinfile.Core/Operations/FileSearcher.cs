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
			await foreach ((FileEntry, string) item in files.Reader.ReadAllAsync(stop.Token))
			{
				FileEntry entry = item.Item1;
				string directory = item.Item2;
				string temporary = null;
				try
				{
					string path = entry.Path;
					if (!(fs is LocalFileSystem))
					{
						string text;
						temporary = (text = await download(entry, stop.Token));
						path = text;
					}
					using LargeFile largeFile = new LargeFile(path);
					long? num = largeFile.Find(options.Text, 0L, options.MatchCase, null, stop.Token);
					if (num.HasValue)
					{
						long valueOrDefault = num.GetValueOrDefault();
						onHit(new SearchHit(entry, directory, largeFile.ReadLines(largeFile.AlignToLine(valueOrDefault), 1)[0].Text.Trim()));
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
			string directory;
			while (pending.TryPop(out directory))
			{
				stop.Token.ThrowIfCancellationRequested();
				progress?.Report(directory);
				IReadOnlyList<FileEntry> readOnlyList;
				try
				{
					readOnlyList = await fs.ListAsync(directory, stop.Token);
				}
				catch (Exception e) when (CopyEngine.IsExpected(e, stop.Token))
				{
					Fail(directory, e);
					continue;
				}
				foreach (FileEntry item2 in readOnlyList)
				{
					if (!item2.IsHidden || options.IncludeHidden)
					{
						if (item2.IsDirectory && options.Recursive && !item2.IsLink)
						{
							pending.Push(item2.Path);
						}
						Interlocked.Increment(ref scanned);
						if (NameMatches(item2.Name))
						{
							if (options.Text == "")
							{
								onHit(new SearchHit(item2, directory, null));
							}
							else if (!item2.IsDirectory)
							{
								await files.Writer.WriteAsync((item2, directory), stop.Token);
							}
						}
					}
				}
			}
		}
	}
}

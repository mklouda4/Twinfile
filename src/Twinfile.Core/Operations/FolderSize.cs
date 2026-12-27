using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Enumeration;
using System.Threading;
using System.Threading.Tasks;
using Twinfile.Core.FileSystems;

namespace Twinfile.Core.Operations;

/// <param name="Unreadable">Kolik složek nešlo přečíst; velikost je pak jen dolní mez.</param>
public sealed record FolderTotal(long Bytes, int Files, int Unreadable);

public static class FolderSize
{
	private static readonly EnumerationOptions Everything = new EnumerationOptions
	{
		AttributesToSkip = FileAttributes.None,
		IgnoreInaccessible = false,
		BufferSize = 65536
	};

	/// <summary>Sečte soubory a obsah složek. Do odkazů na složky nevstupuje.</summary>
	public static Task<FolderTotal> MeasureAsync(IFileSystem fs, IEnumerable<FileEntry> entries, IProgress<FolderTotal>? progress = null, CancellationToken ct = default)
	{
		return Task.Run(async () =>
		{
			long bytes = 0L;
			int files = 0;
			int unreadable = 0;
			Stack<string> folders = new Stack<string>();
			foreach (FileEntry entry in entries)
			{
				Add(entry.Path, entry.IsDirectory, entry.IsLink, entry.Size);
			}
			Stopwatch clock = Stopwatch.StartNew();
			while (folders.TryPop(out string? folder))
			{
				ct.ThrowIfCancellationRequested();
				if (progress != null && clock.ElapsedMilliseconds >= 100)
				{
					progress.Report(new FolderTotal(bytes, files, unreadable));
					clock.Restart();
				}
				try
				{
					if (fs is LocalFileSystem)
					{
						// Rovnou z výpisu disku, bez položky pro každý soubor je to několikrát rychlejší.
						foreach ((string? path, bool link, long size) in new FileSystemEnumerable<(string?, bool, long)>(folder, (ref FileSystemEntry e) =>
							e.IsDirectory ? (e.ToFullPath(), (e.Attributes & FileAttributes.ReparsePoint) != 0, 0L) : (null, false, e.Length), Everything))
						{
							ct.ThrowIfCancellationRequested();
							Add(path, path != null, link, size);
						}
					}
					else
					{
						foreach (FileEntry entry in await fs.ListAsync(folder, ct))
						{
							Add(entry.Path, entry.IsDirectory, entry.IsLink, entry.Size);
						}
					}
				}
				catch (Exception ex) when (CopyEngine.IsExpected(ex, ct))
				{
					unreadable++;
				}
			}
			return new FolderTotal(bytes, files, unreadable);
			void Add(string? path, bool isDirectory, bool isLink, long size)
			{
				if (!isDirectory)
				{
					bytes += size;
					files++;
				}
				else if (!isLink)
				{
					folders.Push(path!);
				}
			}
		}, ct);
	}
}

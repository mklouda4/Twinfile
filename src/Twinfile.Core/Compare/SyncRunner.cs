using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Localization;
using Twinfile.Core.Operations;

namespace Twinfile.Core.Compare;

public static class SyncRunner
{
	/// <param name="permanent">Strany, na kterých se maže rovnou natrvalo, protože tam koš není a uživatel s tím souhlasil.</param>
	public static async Task<OperationResult> RunAsync(Location left, Location right, IEnumerable<(CompareItem Item, SyncAction Action)> plan, IProgress<CopyProgress>? progress = null, CancellationToken ct = default(CancellationToken), IReadOnlySet<SyncAction>? permanent = null)
	{
		List<(CompareItem Item, SyncAction Action)> list = plan.ToList();
		CopyEngine engine = new CopyEngine((FileEntry _, FileEntry _, CancellationToken _) => Task.FromResult(new ConflictDecision(ConflictChoice.Overwrite, ApplyToAll: true)));
		int done = 0;
		List<OperationError> errors = new List<OperationError>();
		bool[] array = new bool[2] { true, false };
		foreach (bool toRight in array)
		{
			SyncAction action = (toRight ? SyncAction.CopyToRight : SyncAction.CopyToLeft);
			Location origin = (toRight ? left : right);
			Location target = (toRight ? right : left);
			List<CopyItem> list2 = list.Where(((CompareItem Item, SyncAction Action) p) => p.Action == action).Select(((CompareItem Item, SyncAction Action) p) =>
			{
				FileEntry fileEntry = (toRight ? p.Item.Left : p.Item.Right) ?? throw new InvalidOperationException(L.F($"{p.Item.RelativePath} na zdrojové straně není."));
				FileEntry fileEntry2 = (toRight ? p.Item.Right : p.Item.Left);
				return new CopyItem(origin with
				{
					Path = (toRight ? p.Item.LeftDirectory : p.Item.RightDirectory)
				}, fileEntry, target with
				{
					Path = (toRight ? p.Item.RightDirectory : p.Item.LeftDirectory)
				}, fileEntry2?.Name ?? fileEntry.Name);
			}).ToList();
			if (list2.Count != 0)
			{
				OperationResult operationResult = await engine.RunAsync(list2, move: false, progress, ct);
				done += operationResult.FilesDone;
				errors.AddRange(operationResult.Errors);
			}
		}
		SyncAction[] array2 = new SyncAction[2]
		{
			SyncAction.DeleteLeft,
			SyncAction.DeleteRight
		};
		foreach (SyncAction side in array2)
		{
			IFileSystem fs = ((side == SyncAction.DeleteLeft) ? left.FileSystem : right.FileSystem);
			List<FileEntry> entries = (from p in list
				where p.Action == side
				select (side != SyncAction.DeleteLeft) ? p.Item.Right : p.Item.Left).OfType<FileEntry>().ToList();
			if (entries.Count == 0)
			{
				continue;
			}
			await using IWriteBatch batch = await fs.BeginBatchAsync(ct);
			foreach (FileEntry e in entries)
			{
				ct.ThrowIfCancellationRequested();
				try
				{
					if (!(fs is LocalFileSystem) || !RecycleBin.IsSupported || permanent?.Contains(side) == true)
					{
						await fs.DeleteAsync(e, ct);
					}
					else
					{
						await RecycleBin.SendAsync(new string[] { e.Path });
					}
					done++;
				}
				catch (Exception ex) when (CopyEngine.IsExpected(ex, ct))
				{
					errors.Add(new OperationError(e.Path, ex.Message));
				}
			}
			await batch.CommitAsync(ct);
		}
		return new OperationResult(done, 0, errors);
	}
}

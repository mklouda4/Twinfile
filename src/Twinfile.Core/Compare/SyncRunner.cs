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
	/// <summary>Strany, na kterých by plán mazal natrvalo, protože tam koš není.</summary>
	public static IReadOnlySet<SyncAction> PermanentDeletes(Location left, Location right, IEnumerable<(CompareItem Item, SyncAction Action)> plan)
	{
		return plan.Select(p => p.Action).Where(a => (a == SyncAction.DeleteLeft && !RecycleBin.IsAvailable(left)) || (a == SyncAction.DeleteRight && !RecycleBin.IsAvailable(right))).ToHashSet();
	}

	/// <param name="permanent">Strany, na kterých se maže rovnou natrvalo, protože tam koš není a uživatel s tím souhlasil.</param>
	public static async Task<OperationResult> RunAsync(Location left, Location right, IEnumerable<(CompareItem Item, SyncAction Action)> plan, IProgress<CopyProgress>? progress = null, CancellationToken ct = default(CancellationToken), IReadOnlySet<SyncAction>? permanent = null)
	{
		List<(CompareItem Item, SyncAction Action)> items = plan.ToList();
		CopyEngine engine = new CopyEngine((FileEntry _, FileEntry _, CancellationToken _) => Task.FromResult(new ConflictDecision(ConflictChoice.Overwrite, ApplyToAll: true)));
		int done = 0;
		List<OperationError> errors = new List<OperationError>();
		foreach (bool toRight in new[] { true, false })
		{
			SyncAction action = (toRight ? SyncAction.CopyToRight : SyncAction.CopyToLeft);
			Location origin = (toRight ? left : right);
			Location target = (toRight ? right : left);
			List<CopyItem> copies = items.Where(((CompareItem Item, SyncAction Action) p) => p.Action == action).Select(((CompareItem Item, SyncAction Action) p) =>
			{
				FileEntry source = (toRight ? p.Item.Left : p.Item.Right) ?? throw new InvalidOperationException(L.F($"{p.Item.RelativePath} na zdrojové straně není."));
				FileEntry? existing = (toRight ? p.Item.Right : p.Item.Left);
				return new CopyItem(origin with
				{
					Path = (toRight ? p.Item.LeftDirectory : p.Item.RightDirectory)
				}, source, target with
				{
					Path = (toRight ? p.Item.RightDirectory : p.Item.LeftDirectory)
				}, existing?.Name ?? source.Name);
			}).ToList();
			if (copies.Count != 0)
			{
				OperationResult result = await engine.RunAsync(copies, move: false, progress, ct);
				done += result.FilesDone;
				errors.AddRange(result.Errors);
			}
		}
		foreach (SyncAction side in new[] { SyncAction.DeleteLeft, SyncAction.DeleteRight })
		{
			IFileSystem fs = ((side == SyncAction.DeleteLeft) ? left.FileSystem : right.FileSystem);
			List<FileEntry> entries = (from p in items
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

using Twinfile.Core.FileSystems;

namespace Twinfile.Core.Compare;

public sealed record CompareItem(string RelativePath, FileEntry? Left, FileEntry? Right, string LeftDirectory, string RightDirectory, CompareState State, string? Note = null)
{
	public bool IsDirectory => (Left ?? Right)!.IsDirectory;

	public string Name => (Left ?? Right)!.Name;

	public SyncAction SuggestedAction
	{
		get
		{
			switch (State)
			{
			case CompareState.LeftOnly:
			case CompareState.LeftNewer:
				return SyncAction.CopyToRight;
			case CompareState.RightOnly:
			case CompareState.RightNewer:
				return SyncAction.CopyToLeft;
			default:
				return SyncAction.None;
			}
		}
	}
}

namespace Twinfile.Core.Git;

public enum GitState
{
	None,
	Untracked,
	Added,
	Modified,
	Deleted,
	Renamed,
	Conflicted
}

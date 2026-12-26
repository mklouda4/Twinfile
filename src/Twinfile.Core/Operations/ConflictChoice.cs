namespace Twinfile.Core.Operations;

public enum ConflictChoice
{
	Overwrite,
	OverwriteOlder,
	Skip,
	KeepBoth,
	Cancel
}

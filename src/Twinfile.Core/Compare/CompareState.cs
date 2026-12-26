namespace Twinfile.Core.Compare;

public enum CompareState
{
	Same,
	LeftOnly,
	RightOnly,
	LeftNewer,
	RightNewer,
	Different,
	Error
}

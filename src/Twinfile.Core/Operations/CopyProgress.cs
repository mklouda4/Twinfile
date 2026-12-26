namespace Twinfile.Core.Operations;

public sealed record CopyProgress(string CurrentFile, long BytesDone, long BytesTotal, int FilesDone, int FilesTotal, double BytesPerSecond);

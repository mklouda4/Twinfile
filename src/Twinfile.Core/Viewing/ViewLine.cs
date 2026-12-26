namespace Twinfile.Core.Viewing;

public sealed record ViewLine(long Offset, int ByteLength, string Text)
{
	public long End => Offset + ByteLength;
}

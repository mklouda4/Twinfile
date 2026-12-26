namespace Twinfile.Core.Operations;

public sealed record ConflictDecision(ConflictChoice Choice, bool ApplyToAll = false);

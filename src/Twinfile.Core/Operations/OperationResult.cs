using System.Collections.Generic;

namespace Twinfile.Core.Operations;

public sealed record OperationResult(int FilesDone, int Skipped, IReadOnlyList<OperationError> Errors);

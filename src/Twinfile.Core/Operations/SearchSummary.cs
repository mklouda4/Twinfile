using System.Collections.Generic;

namespace Twinfile.Core.Operations;

public sealed record SearchSummary(int Scanned, IReadOnlyList<OperationError> Errors);

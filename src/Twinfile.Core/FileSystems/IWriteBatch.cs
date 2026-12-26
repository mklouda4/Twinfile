using System;
using System.Threading;
using System.Threading.Tasks;

namespace Twinfile.Core.FileSystems;

public interface IWriteBatch : IAsyncDisposable
{
	Task CommitAsync(CancellationToken ct = default(CancellationToken));
}

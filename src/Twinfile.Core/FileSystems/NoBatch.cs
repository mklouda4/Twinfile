using System;
using System.Threading;
using System.Threading.Tasks;

namespace Twinfile.Core.FileSystems;

public sealed class NoBatch : IWriteBatch, IAsyncDisposable
{
	public static readonly NoBatch Instance = new NoBatch();

	public Task CommitAsync(CancellationToken ct = default(CancellationToken))
	{
		return Task.CompletedTask;
	}

	public ValueTask DisposeAsync()
	{
		return ValueTask.CompletedTask;
	}
}

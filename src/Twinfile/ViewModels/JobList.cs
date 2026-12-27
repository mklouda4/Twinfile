using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Operations;

namespace Twinfile.App.ViewModels;

public sealed class JobList
{
	public ObservableCollection<JobVm> Running { get; } = new ObservableCollection<JobVm>();

	public async Task<OperationResult?> RunAsync(string title, Func<JobVm, Task<OperationResult>> work, params IReadOnlyList<IFileSystem> uses)
	{
		JobVm job = new JobVm(title, uses);
		Running.Add(job);
		try
		{
			return await Task.Run(() => work(job));
		}
		catch (OperationCanceledException)
		{
			return null;
		}
		finally
		{
			Running.Remove(job);
		}
	}
}

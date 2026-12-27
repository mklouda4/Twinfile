using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Twinfile.App.Services;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Localization;
using Twinfile.Core.Operations;

namespace Twinfile.App.ViewModels;

public sealed partial class JobVm(string title, params IReadOnlyList<IFileSystem> uses) : ObservableObject, IProgress<CopyProgress>
{
	private readonly CancellationTokenSource _cts = new CancellationTokenSource();

	public string Title => title;

	/// <summary>Souborové systémy, se kterými úloha pracuje. Do jejího konce se nesmí odpojit.</summary>
	public IReadOnlyList<IFileSystem> Uses => uses;

	public CancellationToken Token => _cts.Token;

	[ObservableProperty]
	public partial double Percent { get; private set; }

	[ObservableProperty]
	public partial bool IsIndeterminate { get; private set; } = true;

	[ObservableProperty]
	public partial string Detail { get; private set; } = L.T("Připravuji…");

	[RelayCommand]
	private void Cancel()
	{
		Detail = L.T("Ruším…");
		_cts.Cancel();
	}

	public void Report(CopyProgress p)
	{
		Dispatcher.UIThread.Post(() =>
		{
			if (!_cts.IsCancellationRequested)
			{
				IsIndeterminate = p.BytesTotal == 0;
				Percent = ((p.BytesTotal == 0L) ? 0.0 : (100.0 * (double)p.BytesDone / (double)p.BytesTotal));
				TimeSpan timeSpan = ((p.BytesPerSecond > 1.0) ? TimeSpan.FromSeconds((double)(p.BytesTotal - p.BytesDone) / p.BytesPerSecond) : TimeSpan.Zero);
				Detail = L.F($"{p.FilesDone:#,0} z {p.FilesTotal:#,0} · {Format.Size(p.BytesDone)} z {Format.Size(p.BytesTotal)} · {Format.Size((long)p.BytesPerSecond)}/s") + ((timeSpan.TotalSeconds >= 2.0) ? L.F($" · zbývá {timeSpan:h\\:mm\\:ss}") : "");
			}
		});
	}
}

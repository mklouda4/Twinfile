using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Twinfile.App.Services;
using Twinfile.Core.Localization;

namespace Twinfile.App.Controls;

public sealed class DriveHeader : StackPanel
{
	private const double BarWidth = 150.0;

	private static readonly ConcurrentDictionary<string, bool> Waiting = new ConcurrentDictionary<string, bool>();

	private readonly string _path;

	private readonly TextBlock _details = new TextBlock
	{
		Classes = { "muted" },
		FontSize = 12.0,
		VerticalAlignment = VerticalAlignment.Center
	};

	private readonly Border _fill = new Border
	{
		Height = 4.0,
		CornerRadius = new CornerRadius(2.0),
		HorizontalAlignment = HorizontalAlignment.Left
	};

	private readonly Border _bar;

	public string Details => _details.Text ?? "";

	public DriveHeader(string name, string path)
	{
		_path = path;
		Spacing = 3.0;
		_bar = new Border
		{
			Width = BarWidth,
			Height = 4.0,
			CornerRadius = new CornerRadius(2.0),
			HorizontalAlignment = HorizontalAlignment.Left,
			Child = _fill,
			IsVisible = false
		};
		_bar[!Border.BackgroundProperty] = this.GetResourceObservable("Line").ToBinding();
		Children.Add(new StackPanel
		{
			Orientation = Orientation.Horizontal,
			Spacing = 8.0,
			Children = 
			{
				(Control)new TextBlock
				{
					Text = name
				},
				(Control)_details
			}
		});
		Children.Add(_bar);
	}

	public async Task RefreshAsync()
	{
		if (!Waiting.TryAdd(_path, value: true))
		{
			return;
		}
		(long Total, long Free, string Label)? drive;
		try
		{
			drive = await Task.Factory.StartNew(() =>
			{
				try
				{
					DriveInfo driveInfo = new DriveInfo(_path);
					return driveInfo.IsReady && driveInfo.TotalSize > 0 ? (driveInfo.TotalSize, driveInfo.AvailableFreeSpace, driveInfo.VolumeLabel) : ((long, long, string)?)null;
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
				{
					return ((long, long, string)?)null;
				}
			}, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
		}
		finally
		{
			Waiting.TryRemove(_path, out var _);
		}
		_bar.IsVisible = drive != null;
		if (drive is var (total, free, label))
		{
			double used = Math.Clamp(1.0 - (double)free / total, 0.0, 1.0);
			int percent = free > 0 ? Math.Min(99, (int)Math.Round(used * 100.0)) : 100;
			_details.Text = L.F($"{percent} % · volné {Format.Size(free)}");
			_fill.Width = Math.Max(2.0, BarWidth * used);
			if (used >= 0.9)
			{
				_fill.Background = Brush.Parse("#E5484D");
			}
			else
			{
				_fill[!Border.BackgroundProperty] = this.GetResourceObservable("Accent").ToBinding();
			}
			ToolTip.SetTip(this, L.F($"{(label == "" ? _path : label + " (" + _path + ")")}\nObsazeno {Format.Size(total - free)} z {Format.Size(total)}\nVolné {Format.Size(free)}"));
		}
		else
		{
			_details.Text = L.T("nedostupný");
			ToolTip.SetTip(this, _path);
		}
	}
}

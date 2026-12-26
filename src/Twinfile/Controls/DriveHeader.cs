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
			Width = 150.0,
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
		(long, long, string)? tuple;
		try
		{
			tuple = await Task.Factory.StartNew(() =>
			{
				try
				{
					DriveInfo driveInfo = new DriveInfo(_path);
					return (driveInfo.IsReady && driveInfo.TotalSize > 0) ? new (long, long, string)?((driveInfo.TotalSize, driveInfo.AvailableFreeSpace, driveInfo.VolumeLabel)) : (((long, long, string)?)null);
				}
				catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) ? true : false)
				{
					return ((long, long, string)?)null;
				}
			}, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
		}
		finally
		{
			Waiting.TryRemove(_path, out var _);
		}
		_bar.IsVisible = tuple.HasValue;
		if (tuple.HasValue)
		{
			(long, long, string) valueOrDefault = tuple.GetValueOrDefault();
			long item = valueOrDefault.Item1;
			long item2 = valueOrDefault.Item2;
			string item3 = valueOrDefault.Item3;
			double num = Math.Clamp(1.0 - (double)item2 / (double)item, 0.0, 1.0);
			int num2 = ((item2 > 0) ? Math.Min(99, (int)Math.Round(num * 100.0)) : 100);
			_details.Text = L.F($"{num2} % · volné {Format.Size(item2)}");
			_fill.Width = Math.Max(2.0, 150.0 * num);
			if (num >= 0.9)
			{
				_fill.Background = Brush.Parse("#E5484D");
			}
			else
			{
				_fill[!Border.BackgroundProperty] = this.GetResourceObservable("Accent").ToBinding();
			}
			ToolTip.SetTip(this, L.F(FormattableStringFactory.Create("{0}\nObsazeno {1} z {2}\nVolné {3}", (item3 == "") ? _path : (item3 + " (" + _path + ")"), Format.Size(item - item2), Format.Size(item), Format.Size(item2))));
		}
		else
		{
			_details.Text = L.T("nedostupný");
			ToolTip.SetTip(this, _path);
		}
	}
}

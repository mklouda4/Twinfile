using System;
using System.CodeDom.Compiler;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Twinfile.App.Controls;
using Twinfile.App.Services;
using Twinfile.Core.Localization;
using Twinfile.Core.Operations;

namespace Twinfile.App.Views;

public partial class CommandLine : UserControl
{
	private readonly List<string> _history = new List<string>();

	private int _position;

	private CancellationTokenSource? _running;

	public OutputList Output { get; } = new OutputList();

	public Settings? Settings { get; set; }

	public Func<string?> Directory { get; set; } = () => (string?)null;

	public bool IsRunning => _running != null;

	public ShellKind Kind
	{
		get
		{
			Settings settings = Settings;
			if (settings == null || !Shell.Available.Contains(settings.Shell))
			{
				return Shell.Available[0];
			}
			return settings.Shell;
		}
	}

	public event Func<string, Task>? DirectoryChangeRequested;

	public event Action<ShellKind>? TerminalRequested;

	public event Action? Finished;

	public event Action? Left;

	public CommandLine()
	{
		InitializeComponent();
		Host.Children.Add(Output.WithScrollBar());
		Input.AddHandler(InputElement.KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
		Output.KeyDown += (object? _, KeyEventArgs e) =>
		{
			if (e.Key == Key.Escape)
			{
				HideOutput();
				e.Handled = true;
			}
		};
		StopButton.Click += (object? _, RoutedEventArgs _) =>
		{
			Stop();
		};
		HideButton.Click += (object? _, RoutedEventArgs _) =>
		{
			HideOutput();
		};
		AttachedToVisualTree += (object? _, VisualTreeAttachmentEventArgs _) =>
		{
			TerminalScheme.Changed += ApplyLook;
			ApplyLook();
		};
		DetachedFromVisualTree += (object? _, VisualTreeAttachmentEventArgs _) =>
		{
			TerminalScheme.Changed -= ApplyLook;
		};
	}

	private void ApplyLook()
	{
		Palette palette = Palette.ForTerminal();
		OutputPanel.Background = palette.Back;
		HideButton.Foreground = palette.Ink;
		string[] array = new string[3] { "", "PointerOver", "Focused" };
		foreach (string text in array)
		{
			Input.Resources.Remove("TextControlBackground" + text);
			Input.Resources.Remove("TextControlForeground" + text);
			if ((object)TerminalScheme.Current != null)
			{
				Palette palette2 = Palette.ForTerminal();
				Input.Resources["TextControlBackground" + text] = palette2.Back;
				Input.Resources["TextControlForeground" + text] = palette2.Ink;
			}
		}
		if ((object)TerminalScheme.Current == null)
		{
			Input.ClearValue(TextBox.CaretBrushProperty);
		}
		else
		{
			Input.CaretBrush = Palette.ForTerminal().Ink;
		}
	}

	public void UpdatePrompt()
	{
		string text = Directory();
		Prompt.Text = ((text == null) ? "" : (text + ">"));
		Input.PlaceholderText = ((text == null) ? L.T("Příkazy jdou spouštět jen ve složce na disku") : "");
		Input.IsEnabled = text != null;
	}

	public void FocusInput()
	{
		Input.Focus();
	}

	public void Insert(string name)
	{
		string text = Input.Text ?? "";
		int num = Math.Clamp(Input.CaretIndex, 0, text.Length);
		string text2 = Shell.Quote(Kind, name) + " ";
		if (num > 0 && text[num - 1] != ' ')
		{
			text2 = " " + text2;
		}
		Input.Text = text.Insert(num, text2);
		Input.CaretIndex = num + text2.Length;
	}

	public void Stop()
	{
		_running?.Cancel();
	}

	private void HideOutput()
	{
		OutputPanel.IsVisible = false;
		Left?.Invoke();
	}

	private async void OnKey(object? sender, KeyEventArgs e)
	{
		bool flag = e.KeyModifiers == KeyModifiers.Shift;
		switch (e.Key)
		{
		default:
			return;
		case Key.Return:
			if (flag || e.KeyModifiers == KeyModifiers.None)
			{
				e.Handled = true;
				await ExecuteAsync(Input.Text ?? "", flag);
			}
			return;
		case Key.Up:
			if (_position > 0)
			{
				Show(--_position);
				break;
			}
			return;
		case Key.Down:
			if (_position < _history.Count)
			{
				Show(++_position);
				break;
			}
			return;
		case Key.C:
			if (e.KeyModifiers == KeyModifiers.Control && IsRunning && Input.SelectionStart == Input.SelectionEnd)
			{
				Stop();
				break;
			}
			return;
		case Key.Escape:
			if (!string.IsNullOrEmpty(Input.Text))
			{
				Input.Text = "";
			}
			else
			{
				HideOutput();
			}
			break;
		}
		e.Handled = true;
	}

	private void Show(int index)
	{
		Input.Text = ((index < _history.Count) ? _history[index] : "");
		Input.CaretIndex = Input.Text.Length;
	}

	public async Task ExecuteAsync(string command, bool inWindow)
	{
		command = command.Trim();
		if (command == "")
		{
			return;
		}
		string text = Directory();
		if (text == null)
		{
			return;
		}
		try
		{
			ShellKind? shellKind = Shell.AsShell(command);
			if (shellKind.HasValue)
			{
				ShellKind valueOrDefault = shellKind.GetValueOrDefault();
				Remember(command);
				if (inWindow)
				{
					OpenTerminal(valueOrDefault, text);
				}
				else
				{
					TerminalRequested?.Invoke(valueOrDefault);
				}
				return;
			}
			if (inWindow)
			{
				Remember(command);
				Process.Start(Shell.BuildWindow(Kind, command, text))?.Dispose();
				return;
			}
			string text2 = Shell.ChangeDirectoryTarget(command, text);
			if (text2 != null)
			{
				Remember(command);
				Func<string, Task> func = DirectoryChangeRequested;
				if (func != null)
				{
					await func(text2);
				}
			}
			else if (command.Equals("cls", StringComparison.OrdinalIgnoreCase) || command == "clear")
			{
				Remember(command);
				Output.Clear();
			}
			else
			{
				OutputPanel.IsVisible = true;
				if (IsRunning)
				{
					Output.Append(new (string, OutputKind)[] { (L.T("Předchozí příkaz ještě běží. Zastavíš ho Ctrl+C."), OutputKind.Error) });
					return;
				}
				Remember(command);
				await RunAsync(command, text);
			}
		}
		catch (Exception ex) when ((ex is Win32Exception || ex is ArgumentException || ex is IOException) ? true : false)
		{
			OutputPanel.IsVisible = true;
			Output.Append(new (string, OutputKind)[] { (ex.Message, OutputKind.Error) });
		}
	}

	public static void OpenTerminal(ShellKind kind, string directory)
	{
		Process.Start(Shell.BuildWindow(kind, null, directory))?.Dispose();
	}

	private void Remember(string command)
	{
		_history.Remove(command);
		_history.Add(command);
		_position = _history.Count;
		Input.Text = "";
	}

	private async Task RunAsync(string command, string directory)
	{
		CancellationTokenSource running = (_running = new CancellationTokenSource());
		StopButton.IsVisible = true;
		Output.Append(new (string, OutputKind)[] { (directory + "> " + command, OutputKind.Command) });
		ConcurrentQueue<(string, OutputKind)> lines = new ConcurrentQueue<(string, OutputKind)>();
		DispatcherTimer timer = new DispatcherTimer
		{
			Interval = TimeSpan.FromMilliseconds(60L)
		};
		timer.Tick += (object? _, EventArgs _) =>
		{
			Flush();
		};
		timer.Start();
		Stopwatch clock = Stopwatch.StartNew();
		ShellKind kind = Kind;
		string item;
		try
		{
			int num = await Task.Run(() => Shell.RunAsync(Shell.Build(kind, command, directory), (string text, bool isError) =>
			{
				lines.Enqueue((text, (!isError) ? OutputKind.Text : OutputKind.Error));
			}, running.Token));
			item = L.F($"Kód {num} · {clock.Elapsed.TotalSeconds:0.0} s");
		}
		catch (OperationCanceledException)
		{
			item = L.T("Zastaveno");
		}
		finally
		{
			timer.Stop();
			Flush();
			_running = null;
			StopButton.IsVisible = false;
		}
		Output.Append(new (string, OutputKind)[] { (item, OutputKind.Result) });
		Finished?.Invoke();
		void Flush()
		{
			if (!lines.IsEmpty)
			{
				List<(string, OutputKind)> list = new List<(string, OutputKind)>();
				(string, OutputKind) result;
				while (lines.TryDequeue(out result))
				{
					list.Add(result);
				}
				Output.Append(list);
			}
		}
	}
}

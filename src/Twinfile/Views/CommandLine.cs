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

	public bool IsOutputVisible => OutputPanel.IsVisible;

	/// <summary>Bez řádky zůstane jen výstup a tlačítko Zastavit.</summary>
	public bool IsInputVisible
	{
		get => Input.IsVisible;
		set => Input.IsVisible = Prompt.IsVisible = ScriptsButton.IsVisible = value;
	}

	public ShellKind Kind
	{
		get
		{
			Settings? settings = Settings;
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
			if (TerminalScheme.Current is not null)
			{
				Palette palette2 = Palette.ForTerminal();
				Input.Resources["TextControlBackground" + text] = palette2.Back;
				Input.Resources["TextControlForeground" + text] = palette2.Ink;
			}
		}
		if (TerminalScheme.Current is null)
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
		string? text = Directory();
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
		int caret = Math.Clamp(Input.CaretIndex, 0, text.Length);
		string insert = Shell.Quote(Kind, name) + " ";
		if (caret > 0 && text[caret - 1] != ' ')
		{
			insert = " " + insert;
		}
		Input.Text = text.Insert(caret, insert);
		Input.CaretIndex = caret + insert.Length;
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
		bool inWindow = e.KeyModifiers == KeyModifiers.Shift;
		switch (e.Key)
		{
		default:
			return;
		case Key.Return:
			if (inWindow || e.KeyModifiers == KeyModifiers.None)
			{
				e.Handled = true;
				await ExecuteAsync(Input.Text ?? "", inWindow);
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
		string? text = Directory();
		if (text == null)
		{
			return;
		}
		try
		{
			if (Shell.AsShell(command) is { } shell)
			{
				Remember(command);
				if (inWindow)
				{
					OpenTerminal(shell, text);
				}
				else
				{
					TerminalRequested?.Invoke(shell);
				}
				return;
			}
			if (inWindow)
			{
				Remember(command);
				Process.Start(Shell.BuildWindow(Kind, command, text))?.Dispose();
				return;
			}
			if (Shell.ChangeDirectoryTarget(command, text) is { } target)
			{
				Remember(command);
				if (DirectoryChangeRequested is { } change)
				{
					await change(target);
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
				if (IsBusy())
				{
					return;
				}
				Remember(command);
				ShellKind kind = Kind;
				await RunAsync(command, text, () => Shell.Build(kind, command, text));
			}
		}
		catch (Exception ex) when ((ex is Win32Exception || ex is ArgumentException || ex is IOException) ? true : false)
		{
			OutputPanel.IsVisible = true;
			Output.Append(new (string, OutputKind)[] { (ex.Message, OutputKind.Error) });
		}
	}

	/// <param name="files">Soubory, které skript dostane jako parametry.</param>
	public async Task RunScriptAsync(Script script, IReadOnlyList<string> files, string directory)
	{
		OutputPanel.IsVisible = true;
		if (!IsBusy())
		{
			await RunAsync(script.Name, directory, () => Shell.BuildScript(script.Kind, script.Path, files, directory));
		}
	}

	private bool IsBusy()
	{
		if (IsRunning)
		{
			Output.Append(new (string, OutputKind)[] { (L.T("Předchozí příkaz ještě běží. Zastavíš ho Ctrl+C."), OutputKind.Error) });
		}
		return IsRunning;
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

	private async Task RunAsync(string command, string directory, Func<ProcessStartInfo> build)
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
		string item;
		try
		{
			int num = await Task.Run(() => Shell.RunAsync(build(), (string text, bool isError) =>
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

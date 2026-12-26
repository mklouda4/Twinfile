using System;
using System.CodeDom.Compiler;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Twinfile.App.Controls;
using Twinfile.App.Services;
using Twinfile.Core.Localization;
using Twinfile.Core.Viewing;

namespace Twinfile.App.Views;

public partial class ViewerWindow : Window
{
	private readonly LargeFile _file;

	private CancellationTokenSource? _search;

	private bool _wrapped;

	public ViewerCanvas Canvas { get; } = new ViewerCanvas();

	public ViewerWindow()
		: this(Environment.ProcessPath, "")
	{
	}

	public ViewerWindow(string path, string name)
	{
		InitializeComponent();
		Title = name + L.T(" – prohlížeč");
		_file = new LargeFile(path);
		Host.Children.Add(Canvas.WithScrollBar());
		Canvas.PositionChanged += UpdatePosition;
		Canvas.File = _file;
		Canvas.Hex = _file.LooksBinary;
		HexButton.IsChecked = Canvas.Hex;
		HexButton.IsCheckedChanged += (object? _, RoutedEventArgs _) =>
		{
			Canvas.Hex = HexButton.IsChecked == true;
		};
		WrapButton.IsCheckedChanged += (object? _, RoutedEventArgs _) =>
		{
			Canvas.Wrap = WrapButton.IsChecked == true;
		};
		EncodingBox.ItemsSource = new string[4] { "UTF-8", "Windows-1250", "UTF-16 LE", "UTF-16 BE" };
		EncodingBox.SelectedIndex = (int)_file.Kind;
		EncodingBox.SelectionChanged += (object? _, SelectionChangedEventArgs _) =>
		{
			_file.Kind = (TextKind)EncodingBox.SelectedIndex;
			Canvas.GoTo(Canvas.Top);
		};
		FindButton.Click += async (object? _, RoutedEventArgs _) =>
		{
			await FindAsync();
		};
		AddHandler(InputElement.KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
		Opened += (object? _, EventArgs _) =>
		{
			Canvas.Focus();
		};
		Closed += (object? _, EventArgs _) =>
		{
			_search?.Cancel();
			Canvas.File = null;
			_file.Dispose();
		};
	}

	private void UpdatePosition()
	{
		if (Canvas.File != null)
		{
			long length = _file.Length;
			PositionText.Text = $"{(100.0 * (double)Canvas.Top / (double)Math.Max(1L, length)).ToString("0.#", Format.Culture)} % · {Canvas.Top.ToString("#,0", Format.Culture)} / {length.ToString("#,0", Format.Culture)} B ({Format.Size(length)})";
		}
	}

	private async void OnKey(object? sender, KeyEventArgs e)
	{
		bool isKeyboardFocusWithin = SearchBox.IsKeyboardFocusWithin;
		if (e.Key == Key.Escape)
		{
			if (_search != null)
			{
				_search.Cancel();
			}
			else if (isKeyboardFocusWithin)
			{
				Canvas.Focus();
			}
			else
			{
				Close();
			}
		}
		else if (e.Key == Key.F3 || ((e.Key == Key.Return) & isKeyboardFocusWithin))
		{
			await FindAsync();
		}
		else if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
		{
			SearchBox.Focus();
			SearchBox.SelectAll();
		}
		else if (!isKeyboardFocusWithin && e.KeyModifiers == KeyModifiers.None && e.Key == Key.H)
		{
			HexButton.IsChecked = !HexButton.IsChecked;
		}
		else
		{
			if (isKeyboardFocusWithin || e.KeyModifiers != KeyModifiers.None || e.Key != Key.W)
			{
				return;
			}
			WrapButton.IsChecked = !WrapButton.IsChecked;
		}
		e.Handled = true;
	}

	public async Task FindAsync()
	{
		string text = SearchBox.Text ?? "";
		if (text == "")
		{
			SearchBox.Focus();
			return;
		}
		_search?.Cancel();
		CancellationTokenSource search = (_search = new CancellationTokenSource());
		long? hit = Canvas.Hit;
		long num;
		if (hit.HasValue)
		{
			long valueOrDefault = hit.GetValueOrDefault();
			if (valueOrDefault >= Canvas.Top)
			{
				num = valueOrDefault + 2;
				goto IL_00d8;
			}
		}
		num = Canvas.Top;
		goto IL_00d8;
		IL_00d8:
		long from = num;
		from -= from % 2;
		Progress<double> progress = new Progress<double>((double p) =>
		{
			if (search == _search)
			{
				Message.Text = L.F($"Hledám… {p:P0} (Esc ruší)");
			}
		});
		Message.Text = L.T("Hledám…");
		try
		{
			long? num2 = await _file.FindAsync(text, from, CaseBox.IsChecked == true, progress, search.Token);
			if (!num2.HasValue && from > 0)
			{
				num2 = await _file.FindAsync(text, 0L, CaseBox.IsChecked == true, progress, search.Token);
				if (num2.HasValue)
				{
					_wrapped = true;
				}
			}
			_search = null;
			if (num2.HasValue)
			{
				long valueOrDefault2 = num2.GetValueOrDefault();
				Canvas.ShowHit(valueOrDefault2, Encoding.UTF8.GetByteCount(text));
			}
			TextBlock message = Message;
			string? text2;
			if (num2.HasValue)
			{
				text2 = (_wrapped ? L.T("Hledání pokračovalo od začátku") : "");
			}
			else
			{
				text2 = L.F($"„{text}“ v souboru není");
			}
			message.Text = text2;
			_wrapped = false;
		}
		catch (OperationCanceledException)
		{
			if (search == _search)
			{
				_search = null;
				Message.Text = L.T("Hledání zrušeno");
			}
		}
		catch (IOException ex2)
		{
			_search = null;
			Message.Text = ex2.Message;
		}
	}
}

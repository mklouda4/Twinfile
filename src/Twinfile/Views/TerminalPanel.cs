using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using Iciclecreek.Terminal;
using Twinfile.App.Controls;
using Twinfile.App.Services;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Localization;
using Twinfile.Core.Operations;
using XTerm.Options;

namespace Twinfile.App.Views;

public partial class TerminalPanel : UserControl
{
	private sealed record Session(ShellKind Kind, TerminalControl Control, Button Tab, IFileSystem Server, SshPty? Ssh);

	private readonly List<Session> _sessions = new List<Session>();

	private Session? _current;

	private double? _dragFrom;

	/// <summary>Složka aktivního panelu, pokud je na daném souborovém systému.</summary>
	public Func<IFileSystem, string?> Directory { get; set; } = (IFileSystem _) => (string?)null;

	public TerminalControl? Current => _current?.Control;

	public int SessionCount => _sessions.Count;

	public event Action? NewRequested;

	public event Action? Hidden;

	public TerminalPanel()
	{
		InitializeComponent();
		AddButton.Click += (object? _, RoutedEventArgs _) =>
		{
			NewRequested?.Invoke();
		};
		HideButton.Click += (object? _, RoutedEventArgs _) =>
		{
			Hide();
		};
		GoButton.Click += async (object? _, RoutedEventArgs _) =>
		{
			string text = (_current == null) ? null : Directory(_current.Server);
			if (text != null)
			{
				try
				{
					await GoAsync(text);
				}
				catch (IOException ex) when (TopLevel.GetTopLevel(this) is Window window)
				{
					await Dialogs.MessageAsync(window, L.T("Nepovedlo se"), ex.Message);
				}
			}
		};
		Handle.PointerPressed += (object? _, PointerPressedEventArgs e) =>
		{
			_dragFrom = e.GetPosition(null).Y + Height;
			e.Pointer.Capture(Handle);
		};
		Handle.PointerMoved += (object? _, PointerEventArgs e) =>
		{
			double? dragFrom = _dragFrom;
			if (dragFrom.HasValue)
			{
				double valueOrDefault = dragFrom.GetValueOrDefault();
				Height = Math.Clamp(valueOrDefault - e.GetPosition(null).Y, 120.0, Math.Max(160.0, (TopLevel.GetTopLevel(this)?.Bounds.Height ?? 800.0) - 260.0));
			}
		};
		Handle.PointerReleased += (object? _, PointerReleasedEventArgs _) =>
		{
			_dragFrom = null;
		};
		AttachedToVisualTree += (object? _, VisualTreeAttachmentEventArgs _) =>
		{
			ColorTheme.Changed += ApplyLook;
			TerminalScheme.Changed += ApplyLook;
		};
		DetachedFromVisualTree += (object? _, VisualTreeAttachmentEventArgs _) =>
		{
			ColorTheme.Changed -= ApplyLook;
			TerminalScheme.Changed -= ApplyLook;
		};
	}

	public void Open(ShellKind kind, string directory)
	{
		(string Program, string[] Arguments, string Directory) tuple = Shell.Interactive(kind, directory);
		string item = tuple.Program;
		string[] item2 = tuple.Arguments;
		string item3 = tuple.Directory;
		TerminalControl terminalControl = new TerminalControl
		{
			Process = item
		};
		string[] array = item2;
		int num = array.Length;
		List<string> list = new List<string>(num);
		CollectionsMarshal.SetCount(list, num);
		Span<string> span = CollectionsMarshal.AsSpan(list);
		int num2 = 0;
		ReadOnlySpan<string> readOnlySpan = new ReadOnlySpan<string>(array);
		readOnlySpan.CopyTo(span.Slice(num2, readOnlySpan.Length));
		num2 += readOnlySpan.Length;
		terminalControl.ProcessArgs = list;
		terminalControl.StartingDirectory = item3;
		Add(kind, Shell.Name(kind), terminalControl, LocalFileSystem.Instance, null);
	}

	/// <summary>Otevře terminál nad shellem běžícím na serveru.</summary>
	public void Open(SftpFileSystem server, SshShell shell)
	{
		SshPty pty = new SshPty(shell);
		// Prázdný proces, jinak by si ovládací prvek spustil místní shell.
		Add(ShellKind.Bash, server.DisplayName, new TerminalControl { Process = "" }, server, pty);
	}

	private void Add(ShellKind kind, string title, TerminalControl terminalControl2, IFileSystem server, SshPty? ssh)
	{
		terminalControl2.BufferSize = 10000;
		terminalControl2.FontFamily = RowCanvas.Mono;
		terminalControl2.Options = new TerminalOptions
		{
			Scrollback = 10000,
			ClipboardReadEnabled = false,
			ClipboardWriteEnabled = false,
			MinimumContrastRatio = 4.5
		};
		TextBlock textBlock = new TextBlock
		{
			Text = "×",
			Margin = new Thickness(10.0, 0.0, 0.0, 0.0),
			Padding = new Thickness(3.0, 0.0)
		};
		ToolTip.SetTip(textBlock, L.T("Ukončit terminál"));
		Button button = new Button
		{
			Classes = { "flat" },
			CornerRadius = new CornerRadius(5.0, 5.0, 0.0, 0.0),
			Content = new StackPanel
			{
				Orientation = Orientation.Horizontal,
				Children = 
				{
					(Control)new TextBlock
					{
						Text = title
					},
					(Control)textBlock
				}
			}
		};
		Session session = new Session(kind, terminalControl2, button, server, ssh);
		button.Click += (object? _, RoutedEventArgs _) =>
		{
			Select(session);
		};
		textBlock.PointerPressed += (object? _, PointerPressedEventArgs e) =>
		{
			e.Handled = true;
			Close(session);
		};
		void Exited()
		{
			Avalonia.Threading.Dispatcher.UIThread.Post(() =>
			{
				// Po výpadku spojení zůstane terminál otevřený s vypsaným důvodem.
				if (ssh?.Failed != true)
				{
					Close(session);
				}
			});
		}
		terminalControl2.ProcessExited += (object? _, ProcessExitedEventArgs _) => Exited();
		if (ssh != null)
		{
			ssh.Exited += Exited;
		}
		_sessions.Add(session);
		TabStrip.Children.Add(button);
		Host.Children.Add(terminalControl2);
		ApplyLook();
		IsVisible = true;
		if (ssh != null)
		{
			bool attached = false;
			// Připojit jde až po vykreslení šablony, a do té doby už může být záložka zavřená.
			terminalControl2.TemplateApplied += (object? _, Avalonia.Controls.Primitives.TemplateAppliedEventArgs _) =>
			{
				if (!attached && _sessions.Contains(session))
				{
					attached = true;
					terminalControl2.AttachConnection(ssh);
				}
			};
		}
		Select(session);
	}

	/// <summary>Ukáže běžící terminál. Se zadaným serverem jen takový, který na něm běží.</summary>
	public bool Reveal(SftpFileSystem? server = null)
	{
		if (server != null && _current?.Server != server)
		{
			_current = _sessions.LastOrDefault((Session s) => s.Server == server && !s.Ssh.Failed) ?? _current;
			if (_current?.Server != server)
			{
				return false;
			}
		}
		if ((object)_current == null)
		{
			return false;
		}
		IsVisible = true;
		Select(_current);
		return true;
	}

	public void Hide()
	{
		IsVisible = false;
		Hidden?.Invoke();
	}

	public bool IsOpenOn(IFileSystem server)
	{
		return _sessions.Any((Session s) => s.Server == server);
	}

	public void CloseOn(IFileSystem server)
	{
		foreach (Session session in _sessions.Where((Session s) => s.Server == server).ToList())
		{
			Close(session);
		}
	}

	public void CloseAll()
	{
		foreach (Session item in _sessions.ToList())
		{
			Remove(item);
		}
	}

	public async Task GoAsync(string directory)
	{
		Session s = _current;
		if ((object)s != null)
		{
			if (s.Ssh != null && !Shell.IsSafeOnServer(directory))
			{
				throw new IOException(L.T("Složka má v názvu zvláštní znaky, přejdi do ní v terminálu ručně."));
			}
			string text = ((s.Kind == ShellKind.Bash) ? "\u0015" : "");
			await s.Control.SendInputAsync(text + Shell.ChangeDirectoryCommand(s.Kind, directory) + "\r", CancellationToken.None);
			FocusTerminal(s);
		}
	}

	private void Select(Session session)
	{
		_current = session;
		foreach (Session session2 in _sessions)
		{
			session2.Control.IsVisible = session2 == session;
			Button tab = session2.Tab;
			IBrush background;
			if (!(session2 == session))
			{
				IBrush transparent = Brushes.Transparent;
				background = transparent;
			}
			else
			{
				background = Palette.Current.Back;
			}
			tab.Background = background;
		}
		FocusTerminal(session);
	}

	private void FocusTerminal(Session session)
	{
		Avalonia.Threading.Dispatcher.UIThread.Post(() =>
		{
			if (session == _current && IsVisible)
			{
				session.Control.Focus();
			}
		}, DispatcherPriority.Background);
	}

	private void Remove(Session session)
	{
		if (_sessions.Remove(session))
		{
			TabStrip.Children.Remove(session.Tab);
			Host.Children.Remove(session.Control);
			try
			{
				session.Control.Kill();
			}
			catch (Exception ex) when ((ex is InvalidOperationException || ex is Win32Exception || ex is IOException) ? true : false)
			{
			}
			session.Ssh?.Dispose();
			session.Control.Dispose();
		}
	}

	private void Close(Session session)
	{
		if (!_sessions.Contains(session))
		{
			return;
		}
		bool flag = session == _current;
		Remove(session);
		if (flag)
		{
			_current = _sessions.LastOrDefault();
			if ((object)_current == null)
			{
				Hide();
			}
			else if (IsVisible)
			{
				Select(_current);
			}
		}
	}

	private void ApplyLook()
	{
		Palette palette = Palette.ForTerminal();
		Frame.Background = palette.Back;
		foreach (Session session in _sessions)
		{
			session.Control.Foreground = palette.Ink;
			session.Control.Background = palette.Back;
			session.Control.SelectionBrush = new SolidColorBrush(Color.Parse(ColorTheme.Current.Accent), 0.35);
			session.Control.CursorColor = Color.Parse(TerminalScheme.Current?.Ink ?? ColorTheme.Current.Accent);
			session.Control.FontSize = RowCanvas.FontSizeSetting;
		}
		Session current2 = _current;
		if ((object)current2 == null || !IsVisible)
		{
			return;
		}
		foreach (Session session2 in _sessions)
		{
			Button tab = session2.Tab;
			IBrush background;
			if (!(session2 == current2))
			{
				IBrush transparent = Brushes.Transparent;
				background = transparent;
			}
			else
			{
				background = Palette.Current.Back;
			}
			tab.Background = background;
		}
	}
}

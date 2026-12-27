using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Twinfile.App.Services;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Localization;
using Twinfile.Core.Operations;
using Twinfile.Core.Storage;

namespace Twinfile.App.Views;

public static class Dialogs
{
	private static Window Create(string title, Control content, params Button[] buttons)
	{
		StackPanel stackPanel = new StackPanel
		{
			Orientation = Orientation.Horizontal,
			Spacing = 8.0,
			HorizontalAlignment = HorizontalAlignment.Right
		};
		stackPanel.Children.AddRange(buttons);
		return new Window
		{
			Title = title,
			Width = 500.0,
			SizeToContent = SizeToContent.Height,
			CanResize = false,
			ShowInTaskbar = false,
			WindowStartupLocation = WindowStartupLocation.CenterOwner,
			Content = new StackPanel
			{
				Margin = new Thickness(20.0),
				Spacing = 16.0,
				Children = 
				{
					content,
					(Control)stackPanel
				}
			}
		};
	}

	private static TextBlock Label(string text)
	{
		return new TextBlock
		{
			Text = text,
			TextWrapping = TextWrapping.Wrap
		};
	}

	public static async Task MessageAsync(Window owner, string title, string text)
	{
		Button ok = new Button
		{
			Content = L.T("Zavřít"),
			IsDefault = true,
			IsCancel = true
		};
		Window window = Create(title, new ScrollViewer
		{
			MaxHeight = 360.0,
			Content = new SelectableTextBlock
			{
				Text = text,
				TextWrapping = TextWrapping.Wrap
			}
		}, ok);
		ok.Click += (object? _, RoutedEventArgs _) =>
		{
			window.Close();
		};
		window.Opened += (object? _, EventArgs _) =>
		{
			ok.Focus();
		};
		await window.ShowDialog(owner);
	}

	public static async Task<bool> ConfirmAsync(Window owner, string title, string text, string action)
	{
		Button yes = new Button
		{
			Content = action,
			IsDefault = true
		};
		Button button = new Button
		{
			Content = L.T("Zrušit"),
			IsCancel = true
		};
		Window window = Create(title, Label(text), yes, button);
		yes.Click += (object? _, RoutedEventArgs _) =>
		{
			window.Close(true);
		};
		button.Click += (object? _, RoutedEventArgs _) =>
		{
			window.Close(false);
		};
		window.Opened += (object? _, EventArgs _) =>
		{
			yes.Focus();
		};
		return await window.ShowDialog<bool>(owner);
	}

	public static async Task<string?> PromptAsync(Window owner, string title, string label, string value, string action, bool selectStem = false, bool password = false)
	{
		TextBox box = new TextBox
		{
			Text = value,
			PasswordChar = (password ? '•' : '\0')
		};
		Button button = new Button
		{
			Content = action,
			IsDefault = true
		};
		Button button2 = new Button
		{
			Content = L.T("Zrušit"),
			IsCancel = true
		};
		Window window = Create(title, new StackPanel
		{
			Spacing = 6.0,
			Children = 
			{
				(Control)Label(label),
				(Control)box
			}
		}, button, button2);
		button.Click += (object? _, RoutedEventArgs _) =>
		{
			if (!string.IsNullOrWhiteSpace(box.Text))
			{
				window.Close(box.Text);
			}
		};
		button2.Click += (object? _, RoutedEventArgs _) =>
		{
			window.Close(null);
		};
		window.Opened += (object? _, EventArgs _) =>
		{
			box.Focus();
			box.SelectionStart = 0;
			int length = Path.GetFileNameWithoutExtension(value).Length;
			box.SelectionEnd = ((selectStem && length > 0) ? length : value.Length);
		};
		return await window.ShowDialog<string>(owner);
	}

	public static async Task<ConflictDecision> ConflictAsync(Window owner, FileEntry source, FileEntry target)
	{
		CheckBox all = new CheckBox
		{
			Content = L.T("Použít pro všechny další kolize")
		};
		Window window = Create(L.T("Soubor už existuje"), new StackPanel
		{
			Spacing = 8.0,
			Children = 
			{
				(Control)new TextBlock
				{
					Text = target.Name,
					FontWeight = FontWeight.DemiBold,
					TextWrapping = TextWrapping.Wrap
				},
				(Control)Label(L.F($"V cíli: {Info(target)}\nKopírovaný: {Info(source)}")),
				(Control)all
			}
		});
		StackPanel buttons = (StackPanel)((StackPanel)window.Content!).Children[1];
		Add(L.T("Přepsat"), ConflictChoice.Overwrite);
		Add(L.T("Jen starší"), ConflictChoice.OverwriteOlder);
		Add(L.T("Přeskočit"), ConflictChoice.Skip, isDefault: true);
		Add(L.T("Nechat oba"), ConflictChoice.KeepBoth);
		Add(L.T("Zrušit vše"), ConflictChoice.Cancel);
		return (await window.ShowDialog<ConflictDecision>(owner)) ?? new ConflictDecision(ConflictChoice.Cancel);
		void Add(string text, ConflictChoice choice, bool isDefault = false)
		{
			Button button = new Button
			{
				Content = text,
				IsDefault = isDefault,
				IsCancel = (choice == ConflictChoice.Cancel)
			};
			button.Click += (object? _, RoutedEventArgs _) =>
			{
				window.Close(new ConflictDecision(choice, all.IsChecked == true));
			};
			buttons.Children.Add(button);
		}
		static string Info(FileEntry e)
		{
			return Format.Size(e.Size) + ", " + Format.Date(e.ModifiedUtc);
		}
	}

	public static async Task<(ConnectionProfile Profile, string? Secret, bool Remember)?> ConnectionAsync(Window owner, ConnectionProfile? existing = null)
	{
		ComboBox kind = new ComboBox
		{
			ItemsSource = new string[]
			{
				"SFTP",
				L.T("SMB (sdílená složka)"),
				"S3 (RustFS, MinIO, AWS)",
				L.T("FTPS (šifrované FTP)"),
				L.T("FTP (nešifrované)")
			},
			SelectedIndex = 0,
			HorizontalAlignment = HorizontalAlignment.Stretch
		};
		TextBox name = new TextBox();
		TextBox address = new TextBox();
		TextBox port = new TextBox
		{
			Text = "22"
		};
		TextBox user = new TextBox();
		TextBox secret = new TextBox
		{
			PasswordChar = '•'
		};
		TextBox key = new TextBox();
		TextBox region = new TextBox
		{
			Text = "us-east-1"
		};
		CheckBox remember = new CheckBox
		{
			Content = (Secrets.CanStore ? L.T("Uložit heslo (zašifrované pro můj účet Windows)") : L.T("Heslo jde uložit jen na Windows")),
			IsEnabled = Secrets.CanStore
		};
		TextBlock addressLabel = Label("");
		TextBlock userLabel = Label("");
		TextBlock secretLabel = Label("");
		StackPanel form = new StackPanel
		{
			Spacing = 4.0
		};
		Row(Label(L.T("Typ")), kind);
		Row(Label(L.T("Název")), name);
		Row(addressLabel, address);
		TextBlock plainNote = Label(L.T("Heslo i soubory půjdou po síti nešifrovaně. Jestli to server umí, zvol FTPS nebo SFTP."));
		plainNote.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
		plainNote.MaxWidth = 420.0;
		plainNote.HorizontalAlignment = HorizontalAlignment.Left;
		form.Children.Insert(1, plainNote);
		StackPanel portRow = Row(Label(L.T("Port")), port);
		Row(userLabel, user);
		Row(secretLabel, secret);
		StackPanel keyRow = Row(Label(L.T("Soubor se soukromým klíčem (nepovinné)")), key);
		StackPanel regionRow = Row(Label(L.T("Region")), region);
		form.Children.Add(remember);
		if (existing != null)
		{
			kind.SelectedIndex = (int)existing.Kind;
			name.Text = existing.Name;
			address.Text = existing.Address;
			port.Text = existing.Port.ToString();
			user.Text = existing.User;
			key.Text = existing.PrivateKeyPath;
			region.Text = existing.Region;
			remember.IsChecked = existing.ProtectedSecret != null;
			if (existing.ProtectedSecret != null)
			{
				secret.PlaceholderText = L.T("Uložené, vyplň jen pro změnu");
			}
		}
		kind.SelectionChanged += (object? _, SelectionChangedEventArgs _) =>
		{
			// Ručně zadaný port zůstane, výchozí se přepne podle typu.
			if (port.Text is "22" or "21")
			{
				port.Text = (ConnectionKind)kind.SelectedIndex is ConnectionKind.Ftp or ConnectionKind.Ftps ? "21" : "22";
			}
			Update();
		};
		Update();
		Button button = new Button
		{
			Content = ((existing == null) ? L.T("Připojit") : L.T("Uložit")),
			IsDefault = true
		};
		Button button2 = new Button
		{
			Content = L.T("Zrušit"),
			IsCancel = true
		};
		Window window = Create((existing == null) ? L.T("Nové připojení") : L.T("Upravit připojení"), form, button, button2);
		button.Click += (object? _, RoutedEventArgs _) =>
		{
			int result;
			if (string.IsNullOrWhiteSpace(address.Text))
			{
				address.Focus();
			}
			else if (!int.TryParse(port.Text, out result))
			{
				port.Focus();
			}
			else
			{
				window.Close(true);
			}
		};
		button2.Click += (object? _, RoutedEventArgs _) =>
		{
			window.Close(false);
		};
		window.Opened += (object? _, EventArgs _) =>
		{
			name.Focus();
		};
		if (!(await window.ShowDialog<bool>(owner)))
		{
			return null;
		}
		ConnectionProfile item = new ConnectionProfile
		{
			Kind = (ConnectionKind)kind.SelectedIndex,
			Name = (string.IsNullOrWhiteSpace(name.Text) ? address.Text! : name.Text),
			Address = address.Text!.Trim(),
			Port = int.Parse(port.Text!),
			User = (user.Text ?? ""),
			PrivateKeyPath = (string.IsNullOrWhiteSpace(key.Text) ? null : key.Text.Trim()),
			Region = (region.Text ?? "us-east-1")
		};
		return (item, secret.Text ?? "", remember.IsChecked == true);
		StackPanel Row(TextBlock label, Control input)
		{
			StackPanel stackPanel = new StackPanel
			{
				Spacing = 3.0,
				Margin = new Thickness(0.0, 0.0, 0.0, 6.0),
				Children = 
				{
					(Control)label,
					input
				}
			};
			form.Children.Add(stackPanel);
			return stackPanel;
		}
		void Update()
		{
			ConnectionKind selectedIndex = (ConnectionKind)kind.SelectedIndex;
			TextBlock textBlock = addressLabel;
			textBlock.Text = selectedIndex switch
			{
				ConnectionKind.Sftp or ConnectionKind.Ftp or ConnectionKind.Ftps => L.T("Server"), 
				ConnectionKind.Smb => L.T("Cesta (\\\\server\\sdílení)"), 
				_ => L.T("Adresa (například http://nas:9000)"), 
			};
			textBlock = userLabel;
			textBlock.Text = selectedIndex switch
			{
				ConnectionKind.S3 => "Access key", 
				ConnectionKind.Smb => L.T("Uživatel (prázdné = přihlášený účet)"), 
				ConnectionKind.Ftp or ConnectionKind.Ftps => L.T("Uživatel (prázdné = anonymně)"), 
				_ => L.T("Uživatel"), 
			};
			textBlock = secretLabel;
			textBlock.Text = selectedIndex switch
			{
				ConnectionKind.S3 => "Secret key", 
				ConnectionKind.Sftp => L.T("Heslo (nebo heslo ke klíči)"), 
				_ => L.T("Heslo"), 
			};
			keyRow.IsVisible = selectedIndex == ConnectionKind.Sftp;
			portRow.IsVisible = selectedIndex is ConnectionKind.Sftp or ConnectionKind.Ftp or ConnectionKind.Ftps;
			plainNote.IsVisible = selectedIndex == ConnectionKind.Ftp;
			regionRow.IsVisible = selectedIndex == ConnectionKind.S3;
		}
	}
}

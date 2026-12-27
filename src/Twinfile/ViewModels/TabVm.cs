using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Twinfile.App.Services;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Git;
using Twinfile.Core.Localization;
using Twinfile.Core.Storage;

namespace Twinfile.App.ViewModels;

public sealed partial class TabVm : ObservableObject, IDisposable
{
	private static readonly CompareInfo Names = CultureInfo.GetCultureInfo("cs-CZ").CompareInfo;

	private const CompareOptions NameOptions = CompareOptions.IgnoreCase | CompareOptions.NumericOrdering;

	private readonly AppState _state;

	private readonly Stack<Place> _back = new Stack<Place>();

	private readonly Stack<Place> _forward = new Stack<Place>();

	private readonly DispatcherTimer _reloadTimer = new DispatcherTimer();

	private CancellationTokenSource _loading = new CancellationTokenSource();

	private FileSystemWatcher? _watcher;

	private FileEntry[] _all = Array.Empty<FileEntry>();

	private FileEntry[] _sorted = Array.Empty<FileEntry>();

	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(Title), nameof(PathText), nameof(IsOnServer))]
	public partial Place Place { get; private set; }

	[ObservableProperty]
	public partial bool IsLoading { get; private set; }

	[ObservableProperty]
	public partial string? Error { get; private set; }

	[ObservableProperty]
	public partial string Filter { get; set; } = "";

	[ObservableProperty]
	public partial string Status { get; private set; } = "";

	[ObservableProperty]
	public partial string GitText { get; private set; } = "";

	public FileEntry[] Rows { get; private set; } = Array.Empty<FileEntry>();

	public HashSet<string> Selected { get; } = new HashSet<string>();

	public int Cursor { get; set; }

	public double Scroll { get; set; }

	public GitSnapshot? Git { get; private set; }

	public SortColumn Sort { get; private set; }

	public bool Descending { get; private set; }

	public long LoadTime { get; private set; }

	public Location Location => Place.Location;

	public IFileSystem FileSystem => Location.FileSystem;

	public string PathText => Place.Display;

	public bool IsOnServer => Place.Server != null;

	public bool HasParent
	{
		get
		{
			if (FileSystem.GetParent(Location.Path) == null)
			{
				return (object)Place.Owner != null;
			}
			return true;
		}
	}

	public bool CanBack => _back.Count > 0;

	public bool CanForward => _forward.Count > 0;

	public string Title
	{
		get
		{
			string fileName = Path.GetFileName(Location.Path.TrimEnd(new char[2] { '/', '\\' }));
			string text;
			if (!(fileName != ""))
			{
				text = Place.OwnerItem;
				if (text == null)
				{
					if (!(FileSystem is LocalFileSystem))
					{
						return FileSystem.DisplayName;
					}
					return Location.Path;
				}
			}
			else
			{
				text = fileName;
			}
			return text;
		}
	}

	public FileEntry? Current
	{
		get
		{
			if (Cursor < 0 || Cursor >= Rows.Length)
			{
				return null;
			}
			return Rows[Cursor];
		}
	}

	public IReadOnlyList<FileEntry> Targets
	{
		get
		{
			if (Selected.Count <= 0)
			{
				FileEntry current = Current;
				if ((object)current == null)
				{
					return new List<FileEntry>();
				}
				int num = 1;
				List<FileEntry> list = new List<FileEntry>(num);
				CollectionsMarshal.SetCount(list, num);
				Span<FileEntry> span = CollectionsMarshal.AsSpan(list);
				int index = 0;
				span[index] = current;
				return list;
			}
			return Rows.Where((FileEntry r) => Selected.Contains(r.Name)).ToList();
		}
	}

	public event Action? RowsChanged;

	public event Action? Repaint;

	public TabVm(AppState state, Place start)
	{
		_state = state;
		Place = start;
		_reloadTimer.Tick += async (object? _, EventArgs _) =>
		{
			_reloadTimer.Stop();
			await ReloadAsync();
		};
	}

	/// <summary>Server je otevřený v záložce, nebo se na něj jde vrátit přes Zpět a Vpřed.</summary>
	public bool Uses(IFileSystem server)
	{
		return _back.Concat(_forward).Prepend(Place).Any((Place p) => p.Server == server);
	}

	/// <summary>Zpět a Vpřed přestanou nabízet odpojený server.</summary>
	public void Forget(IFileSystem server)
	{
		foreach (Stack<Place> history in new[] { _back, _forward })
		{
			List<Place> kept = history.Where((Place p) => p.Server != server).Reverse().ToList();
			history.Clear();
			kept.ForEach(history.Push);
		}
		OnPropertyChanged(nameof(CanBack));
		OnPropertyChanged(nameof(CanForward));
	}

	public TagColor? TagOf(FileEntry e)
	{
		return _state.Tags.Get(FileSystem, e.Path);
	}

	public Task GoAsync(Place place, string? select = null)
	{
		return LoadAsync(place, select, () =>
		{
			if (place.Location != Location)
			{
				_back.Push(Place);
				_forward.Clear();
			}
		});
	}

	public Task GoAsync(Location location, string? select = null)
	{
		return GoAsync((location.FileSystem == FileSystem) ? (Place with
		{
			Location = location
		}) : new Place(location), select);
	}

	public async Task UpAsync()
	{
		string parent = FileSystem.GetParent(Location.Path);
		if (parent != null)
		{
			await GoAsync(Location with
			{
				Path = parent
			}, Title);
			return;
		}
		Place owner = Place.Owner;
		if ((object)owner != null)
		{
			await GoAsync(owner, Place.OwnerItem);
		}
	}

	public Task BackAsync()
	{
		if (!_back.TryPeek(out Place result))
		{
			return Task.CompletedTask;
		}
		return LoadAsync(result, Title, () =>
		{
			_back.Pop();
			_forward.Push(Place);
		});
	}

	public Task ForwardAsync()
	{
		if (!_forward.TryPeek(out Place result))
		{
			return Task.CompletedTask;
		}
		return LoadAsync(result, null, () =>
		{
			_forward.Pop();
			_back.Push(Place);
		});
	}

	public Task ReloadAsync(string? select = null)
	{
		return LoadAsync(Place, select ?? Current?.Name, null);
	}

	private async Task LoadAsync(Place place, string? select, Action? onSuccess)
	{
		_loading.Cancel();
		CancellationTokenSource loading = (_loading = new CancellationTokenSource());
		CancellationToken ct = loading.Token;
		bool sameFolder = place.Location == Location;
		IsLoading = true;
		try
		{
			bool showHidden = _state.Settings.ShowHidden;
			var (array, array2, num) = await Task.Run(async () =>
			{
				Stopwatch clock = Stopwatch.StartNew();
				FileEntry[] array3 = (await place.Location.FileSystem.ListAsync(place.Location.Path, ct)).Where((FileEntry e) => showHidden || !e.IsHidden).ToArray();
				return (items: array3, SortItems(array3), ElapsedMilliseconds: clock.ElapsedMilliseconds);
			}, ct);
			if (ct.IsCancellationRequested)
			{
				return;
			}
			onSuccess?.Invoke();
			Error = null;
			FileEntry[] all = array;
			FileEntry[] sorted = array2;
			_all = all;
			_sorted = sorted;
			LoadTime = num;
			_reloadTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(300L, num * 5));
			if (!sameFolder)
			{
				Place = place;
				Selected.Clear();
				Cursor = 0;
				Scroll = 0.0;
				if (Filter != "")
				{
					Filter = "";
				}
				Git = null;
				GitText = "";
			}
			else
			{
				Selected.IntersectWith(array.Select((FileEntry e) => e.Name));
			}
			ApplyFilter(select);
			Watch();
			OnPropertyChanged("CanBack");
			OnPropertyChanged("CanForward");
			OnPropertyChanged("HasParent");
			LoadGitAsync(ct);
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex2)
		{
			if (!ct.IsCancellationRequested)
			{
				Error = place.Display + ": " + ex2.Message;
			}
		}
		finally
		{
			if (loading == _loading)
			{
				IsLoading = false;
			}
		}
	}

	private async Task LoadGitAsync(CancellationToken ct)
	{
		if (!(FileSystem is LocalFileSystem))
		{
			return;
		}
		try
		{
			GitSnapshot gitSnapshot = await Task.Run(() => GitClient.StatusAsync(Location.Path, ct), ct);
			if (!ct.IsCancellationRequested)
			{
				Git = gitSnapshot;
				GitText = ((gitSnapshot == null) ? "" : ("⎇ " + gitSnapshot.Branch + ((gitSnapshot.Ahead > 0) ? $" ↑{gitSnapshot.Ahead}" : "") + ((gitSnapshot.Behind > 0) ? $" ↓{gitSnapshot.Behind}" : "") + ((gitSnapshot.ChangedCount > 0) ? (" · " + Format.Count(gitSnapshot.ChangedCount, "změna", "změny", "změn")) : (" · " + L.T("beze změn")))));
				Repaint?.Invoke();
			}
		}
		catch (OperationCanceledException)
		{
		}
	}

	private void Watch()
	{
		FileSystemWatcher watcher;
		if (!(FileSystem is LocalFileSystem))
		{
			_watcher?.Dispose();
			_watcher = null;
		}
		else if (!(_watcher?.Path == Location.Path))
		{
			_watcher?.Dispose();
			_watcher = null;
			try
			{
				watcher = new FileSystemWatcher(Location.Path)
				{
					InternalBufferSize = 65536
				};
				watcher.Changed += Changed;
				watcher.Created += Changed;
				watcher.Deleted += Changed;
				watcher.Renamed += Changed;
				watcher.Error += Changed;
				watcher.EnableRaisingEvents = true;
				_watcher = watcher;
			}
			catch (Exception ex) when ((ex is IOException || ex is ArgumentException || ex is UnauthorizedAccessException) ? true : false)
			{
			}
		}
		void Changed(object? s, EventArgs e)
		{
			Dispatcher.UIThread.Post(() =>
			{
				if (watcher == _watcher && !_reloadTimer.IsEnabled)
				{
					_reloadTimer.Start();
				}
			});
		}
	}

	private FileEntry[] SortItems(FileEntry[] items)
	{
		int direction = ((!Descending) ? 1 : (-1));
		SortColumn column = Sort;
		(FileEntry Entry, byte[] Key)[] rows = new (FileEntry, byte[])[items.Length];
		if (items.Length < 2000)
		{
			for (int i = 0; i < items.Length; i++)
			{
				AddKey(i);
			}
		}
		else
		{
			Parallel.For(0, items.Length, AddKey);
		}
		Array.Sort(rows, ((FileEntry Entry, byte[] Key) x, (FileEntry Entry, byte[] Key) y) =>
		{
			FileEntry item = x.Entry;
			FileEntry item2 = y.Entry;
			FileEntry fileEntry = item;
			if (fileEntry.IsDirectory != item2.IsDirectory)
			{
				if (!fileEntry.IsDirectory)
				{
					return 1;
				}
				return -1;
			}
			int num;
			switch (column)
			{
			case SortColumn.Size:
				num = fileEntry.Size.CompareTo(item2.Size);
				break;
			case SortColumn.Date:
				num = fileEntry.ModifiedUtc.CompareTo(item2.ModifiedUtc);
				break;
			case SortColumn.Extension:
				if (!fileEntry.IsDirectory)
				{
					num = string.Compare(Path.GetExtension(fileEntry.Name), Path.GetExtension(item2.Name), StringComparison.OrdinalIgnoreCase);
					break;
				}
				goto default;
			default:
				num = 0;
				break;
			}
			int num2 = num;
			if (num2 == 0)
			{
				num2 = ((ReadOnlySpan<byte>)x.Key.AsSpan()).SequenceCompareTo((ReadOnlySpan<byte>)y.Key);
			}
			return direction * ((num2 != 0) ? num2 : string.CompareOrdinal(fileEntry.Name, item2.Name));
		});
		return Array.ConvertAll(rows, ((FileEntry Entry, byte[] Key) r) => r.Entry);
		void AddKey(int num)
		{
			rows[num] = (Entry: items[num], Key: Names.GetSortKey(items[num].Name, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering).KeyData);
		}
	}

	public async Task SortByAsync(SortColumn column)
	{
		Descending = Sort == column && !Descending;
		Sort = column;
		FileEntry[] all = _all;
		string select = Current?.Name;
		FileEntry[] sorted = await Task.Run(() => SortItems(all));
		if (all == _all)
		{
			_sorted = sorted;
			ApplyFilter(select);
		}
	}

	private void ApplyFilter(string? select)
	{
		Rows = ((Filter == "") ? _sorted : _sorted.Where((FileEntry r) => r.Name.Contains(Filter, StringComparison.OrdinalIgnoreCase)).ToArray());
		if (select != null)
		{
			int num = Array.FindIndex(Rows, (FileEntry r) => r.Name == select);
			if (num >= 0)
			{
				Cursor = num;
			}
		}
		Cursor = Math.Clamp(Cursor, 0, Math.Max(0, Rows.Length - 1));
		UpdateStatus();
		RowsChanged?.Invoke();
	}

	public void SelectionChanged()
	{
		UpdateStatus();
		Repaint?.Invoke();
	}

	public void LanguageChanged()
	{
		UpdateStatus();
	}

	private void UpdateStatus()
	{
		if (Selected.Count > 0)
		{
			List<FileEntry> list = Rows.Where((FileEntry r) => Selected.Contains(r.Name)).ToList();
			Status = L.F($"Vybráno {list.Count:#,0} z {Rows.Length:#,0} · {Format.Size(list.Sum((FileEntry r) => r.Size))}");
			return;
		}
		Status = Format.Items(Rows.Length) + " · " + Format.Size(Rows.Sum((FileEntry r) => r.Size)) + ((Filter == "") ? "" : (" " + L.F($"(z celkem {_all.Length:#,0})"))) + L.F($" · načteno za {LoadTime:#,0} ms");
	}

	public void Dispose()
	{
		_loading.Cancel();
		_watcher?.Dispose();
		_watcher = null;
		_reloadTimer.Stop();
	}

	partial void OnFilterChanged(string value)
	{
		ApplyFilter(Current?.Name);
	}
}

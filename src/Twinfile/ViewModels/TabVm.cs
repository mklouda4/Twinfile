using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Twinfile.App.Services;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Git;
using Twinfile.Core.Localization;
using Twinfile.Core.Operations;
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

	/// <summary>Spočítané velikosti složek podle jména. Řadí se podle nich mimo hlavní vlákno, proto neměnný.</summary>
	private ImmutableDictionary<string, FolderTotal> _sizes = ImmutableDictionary<string, FolderTotal>.Empty;

	/// <summary>Které složky mají spočítáno a kdy tehdy byly změněné. Když se datum liší, počítá se znovu.</summary>
	private readonly Dictionary<string, DateTime> _measured = new Dictionary<string, DateTime>();

	/// <summary>Jak dlouho výpočet složky trval. Složka, která se pořád mění, se podle toho přepočítává jen občas.</summary>
	private readonly Dictionary<string, TimeSpan> _durations = new Dictionary<string, TimeSpan>();

	private HashSet<string> _lastSelected = new HashSet<string>();

	/// <summary>Velikosti se počítají samy, ne až po označení složky.</summary>
	private bool _measureAll;

	private bool _isMeasuring;

	private bool _measureChanged;

	private string? _measuring;

	private CancellationTokenSource _measureStop = new CancellationTokenSource();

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

	/// <summary>Záložka je v panelu vidět. Ve skryté se velikosti samy nepočítají.</summary>
	public bool IsShown
	{
		get;
		set
		{
			field = value;
			Measure();
		}
	}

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
			return FileSystem.GetParent(Location.Path) != null || Place.Owner is not null;
		}
	}

	public bool CanBack => _back.Count > 0;

	public bool CanForward => _forward.Count > 0;

	public string Title
	{
		get
		{
			string fileName = Path.GetFileName(Location.Path.TrimEnd(new char[2] { '/', '\\' }));
			if (fileName != "")
			{
				return fileName;
			}
			return Place.OwnerItem ?? (FileSystem is LocalFileSystem ? Location.Path : FileSystem.DisplayName);
		}
	}

	public FileEntry? Current
	{
		get
		{
			return Cursor >= 0 && Cursor < Rows.Length ? Rows[Cursor] : null;
		}
	}

	public IReadOnlyList<FileEntry> Targets
	{
		get
		{
			if (Selected.Count > 0)
			{
				return Rows.Where((FileEntry r) => Selected.Contains(r.Name)).ToList();
			}
			return Current is { } current ? [current] : [];
		}
	}

	/// <summary>Kam po smazání položek postavit kurzor: na nejbližší další, jinak na předchozí.</summary>
	public static FileEntry? NextAfter(IReadOnlyList<FileEntry> rows, int cursor, IEnumerable<FileEntry> removed)
	{
		HashSet<string> paths = removed.Select(e => e.Path).ToHashSet();
		return rows.Skip(cursor).Concat(rows.Take(cursor).Reverse()).FirstOrDefault(r => !paths.Contains(r.Path));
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
		string? parent = FileSystem.GetParent(Location.Path);
		if (parent != null)
		{
			await GoAsync(Location with
			{
				Path = parent
			}, Title);
			return;
		}
		Place? owner = Place.Owner;
		if (owner is not null)
		{
			await GoAsync(owner, Place.OwnerItem);
		}
	}

	public Task BackAsync()
	{
		if (!_back.TryPeek(out Place? result))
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
		if (!_forward.TryPeek(out Place? result))
		{
			return Task.CompletedTask;
		}
		return LoadAsync(result, null, () =>
		{
			_forward.Pop();
			_back.Push(Place);
		});
	}

	/// <summary>Načte složku znovu na přání uživatele, i s velikostmi složek.</summary>
	public Task RefreshAsync()
	{
		_measured.Clear();
		return ReloadAsync();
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
			ImmutableDictionary<string, FolderTotal> sizes = sameFolder ? _sizes : ImmutableDictionary<string, FolderTotal>.Empty;
			var (all, sorted, elapsed, measureAll) = await Task.Run(async () =>
			{
				Stopwatch clock = Stopwatch.StartNew();
				FileEntry[] items = (await place.Location.FileSystem.ListAsync(place.Location.Path, ct)).Where((FileEntry e) => showHidden || !e.IsHidden).ToArray();
				FileEntry[] ordered = SortItems(items, sizes);
				return (items, ordered, clock.ElapsedMilliseconds, _state.Settings.FolderSizes && place.Location.FileSystem is LocalFileSystem && LocalFileSystem.IsOnFixedDisk(place.Location.Path));
			}, ct);
			if (ct.IsCancellationRequested)
			{
				return;
			}
			onSuccess?.Invoke();
			Error = null;
			_all = all;
			_sorted = sorted;
			LoadTime = elapsed;
			_reloadTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(300L, elapsed * 5));
			if (!sameFolder)
			{
				Place = place;
				Selected.Clear();
				ForgetSizes();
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
				Selected.IntersectWith(all.Select((FileEntry e) => e.Name));
				if (_measureAll && !measureAll)
				{
					ForgetSizes();
				}
			}
			_measureAll = measureAll;
			ApplyFilter(select);
			Watch();
			OnPropertyChanged(nameof(CanBack));
			OnPropertyChanged(nameof(CanForward));
			OnPropertyChanged(nameof(HasParent));
			_ = LoadGitAsync(ct);
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception e)
		{
			if (!ct.IsCancellationRequested)
			{
				Error = place.Display + ": " + e.Message;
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
		if (FileSystem is not LocalFileSystem)
		{
			return;
		}
		try
		{
			GitSnapshot? git = await Task.Run(() => GitClient.StatusAsync(Location.Path, ct), ct);
			if (!ct.IsCancellationRequested)
			{
				Git = git;
				GitText = git == null ? "" : "⎇ " + git.Branch
					+ (git.Ahead > 0 ? $" ↑{git.Ahead}" : "")
					+ (git.Behind > 0 ? $" ↓{git.Behind}" : "")
					+ " · " + (git.ChangedCount > 0 ? Format.Count(git.ChangedCount, "změna", "změny", "změn") : L.T("beze změn"));
				Repaint?.Invoke();
			}
		}
		catch (OperationCanceledException)
		{
		}
	}

	private void Watch()
	{
		if (FileSystem is not LocalFileSystem)
		{
			_watcher?.Dispose();
			_watcher = null;
		}
		else if (_watcher?.Path != Location.Path)
		{
			_watcher?.Dispose();
			_watcher = null;
			try
			{
				FileSystemWatcher watcher = new FileSystemWatcher(Location.Path)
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
			catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
			{
			}
		}
		void Changed(object? s, EventArgs e)
		{
			Dispatcher.UIThread.Post(() =>
			{
				if (s == _watcher && !_reloadTimer.IsEnabled)
				{
					_reloadTimer.Start();
				}
			});
		}
	}

	private FileEntry[] SortItems(FileEntry[] items, ImmutableDictionary<string, FolderTotal> sizes)
	{
		int direction = Descending ? -1 : 1;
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
			FileEntry a = x.Entry;
			FileEntry b = y.Entry;
			if (a.IsDirectory != b.IsDirectory)
			{
				// Složky jsou nahoře i při obráceném řazení.
				return a.IsDirectory ? -1 : 1;
			}
			int order = column switch
			{
				SortColumn.Size => SizeOf(a, sizes).CompareTo(SizeOf(b, sizes)),
				SortColumn.Date => a.ModifiedUtc.CompareTo(b.ModifiedUtc),
				SortColumn.Extension when !a.IsDirectory => string.Compare(Path.GetExtension(a.Name), Path.GetExtension(b.Name), StringComparison.OrdinalIgnoreCase),
				_ => 0
			};
			if (order == 0)
			{
				order = x.Key.AsSpan().SequenceCompareTo(y.Key);
			}
			return direction * (order != 0 ? order : string.CompareOrdinal(a.Name, b.Name));
		});
		return Array.ConvertAll(rows, ((FileEntry Entry, byte[] Key) r) => r.Entry);
		void AddKey(int index)
		{
			rows[index] = (items[index], Names.GetSortKey(items[index].Name, NameOptions).KeyData);
		}
	}

	public async Task SortByAsync(SortColumn column)
	{
		Descending = Sort == column && !Descending;
		Sort = column;
		await ResortAsync();
	}

	private async Task ResortAsync()
	{
		FileEntry[] all = _all;
		string? select = Current?.Name;
		ImmutableDictionary<string, FolderTotal> sizes = _sizes;
		FileEntry[] sorted = await Task.Run(() => SortItems(all, sizes));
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
			int index = Array.FindIndex(Rows, (FileEntry r) => r.Name == select);
			if (index >= 0)
			{
				Cursor = index;
			}
		}
		Cursor = Math.Clamp(Cursor, 0, Math.Max(0, Rows.Length - 1));
		Measure();
		UpdateStatus();
		RowsChanged?.Invoke();
	}

	private static long SizeOf(FileEntry entry, ImmutableDictionary<string, FolderTotal> sizes)
	{
		return entry.IsDirectory ? sizes.GetValueOrDefault(entry.Name)?.Bytes ?? 0 : entry.Size;
	}

	/// <summary>Velikost složky do seznamu, „…“ během počítání, jinak nic.</summary>
	public string FolderSizeText(FileEntry folder)
	{
		return _sizes.TryGetValue(folder.Name, out FolderTotal? total) ? (total.Unreadable > 0 ? "≥ " : "") + Format.Size(total.Bytes)
			: _measuring == folder.Name ? "…" : "";
	}

	private void ForgetSizes()
	{
		_sizes = _sizes.Clear();
		_measured.Clear();
		_durations.Clear();
		_measureStop.Cancel();
	}

	/// <summary>Zařadí, co je potřeba spočítat. Volá se po každé změně seznamu a výběru.</summary>
	private void Measure()
	{
		// Složka hluboko uvnitř změněná své datum nemění, označením si uživatel řekne o čerstvou velikost.
		foreach (string name in Selected.Where((string n) => !_lastSelected.Contains(n)))
		{
			_measured.Remove(name);
		}
		_lastSelected = new HashSet<string>(Selected);
		_measureChanged = true;
		if (!_isMeasuring)
		{
			_ = MeasureAsync();
		}
		else if (_measuring != null && !Selected.Contains(_measuring) && (!(_measureAll && IsShown) || Rows.Any(r => Selected.Contains(r.Name) && NeedsMeasuring(r))))
		{
			// Označená složka nečeká, až se dopočítá jiná, která může trvat i minuty.
			_measureStop.Cancel();
		}
	}

	/// <summary>Na serveru by to znamenalo výpis každé složky zvlášť, tam velikost ukážou jen Vlastnosti.</summary>
	private bool NeedsMeasuring(FileEntry entry)
	{
		return entry.IsDirectory && !entry.IsLink && !IsOnServer && (!_measured.TryGetValue(entry.Name, out DateTime modified) || modified != entry.ModifiedUtc);
	}

	/// <summary>Nejdřív označené složky, pak ty bez velikosti a nakonec přepočítání změněných.</summary>
	private List<FileEntry> MeasureQueue()
	{
		bool all = _measureAll && IsShown;
		if (!all && Selected.Count == 0)
		{
			return [];
		}
		return Rows.Where((FileEntry r) => (all || Selected.Contains(r.Name)) && NeedsMeasuring(r))
			.OrderBy((FileEntry r) => Selected.Contains(r.Name) ? 0 : _sizes.ContainsKey(r.Name) ? 2 : 1).ToList();
	}

	private async Task MeasureAsync()
	{
		_isMeasuring = true;
		bool wait = true;
		bool news = false;
		bool started = false;
		Stopwatch shown = Stopwatch.StartNew();
		try
		{
			while (true)
			{
				_measureChanged = false;
				List<FileEntry> queue = MeasureQueue();
				if (queue.Count == 0)
				{
					break;
				}
				started = true;
				foreach (FileEntry folder in queue)
				{
					if (_measureChanged)
					{
						break;
					}
					using CancellationTokenSource stop = new CancellationTokenSource();
					_measureStop = stop;
					_measuring = folder.Name;
					try
					{
						// Při procházení šipkami se výběr hned mění, disk se kvůli tomu číst nemusí.
						TimeSpan pause = wait ? TimeSpan.FromMilliseconds(250) : TimeSpan.Zero;
						if (!Selected.Contains(folder.Name) && _durations.TryGetValue(folder.Name, out TimeSpan last))
						{
							pause = TimeSpan.FromSeconds(Math.Clamp(last.TotalSeconds * 5.0, 1.0, 60.0));
						}
						if (pause > TimeSpan.Zero)
						{
							await Task.Delay(pause, stop.Token);
						}
						Stopwatch clock = Stopwatch.StartNew();
						FolderTotal total = await FolderSize.MeasureAsync(FileSystem, [folder], null, stop.Token);
						stop.Token.ThrowIfCancellationRequested();
						_sizes = _sizes.SetItem(folder.Name, total);
						_measured[folder.Name] = folder.ModifiedUtc;
						_durations[folder.Name] = clock.Elapsed;
						wait = false;
						news = true;
					}
					catch (OperationCanceledException)
					{
						wait = true;
						break;
					}
					finally
					{
						_measuring = null;
						_measureStop = new CancellationTokenSource();
					}
					// Ve složce s tisíci podsložek by překreslení po každé zdržovalo.
					if (shown.ElapsedMilliseconds >= 100)
					{
						UpdateStatus();
						Repaint?.Invoke();
						shown.Restart();
					}
				}
			}
		}
		finally
		{
			_isMeasuring = false;
		}
		if (!started)
		{
			return;
		}
		UpdateStatus();
		Repaint?.Invoke();
		if (news && Sort == SortColumn.Size)
		{
			// Až nakonec, aby řádky během počítání neskákaly.
			await ResortAsync();
		}
	}

	public void SelectionChanged()
	{
		Measure();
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
			List<FileEntry> selected = Rows.Where((FileEntry r) => Selected.Contains(r.Name)).ToList();
			Status = L.F($"Vybráno {selected.Count:#,0} z {Rows.Length:#,0} · {Format.Size(selected.Sum((FileEntry r) => SizeOf(r, _sizes)))}") + (selected.Any(NeedsMeasuring) ? " …" : "");
			return;
		}
		Status = Format.Items(Rows.Length) + " · " + Format.Size(Rows.Sum((FileEntry r) => _measureAll ? SizeOf(r, _sizes) : r.Size))
			+ (_measureAll && Rows.Any((FileEntry r) => r.IsDirectory && !r.IsLink && !_sizes.ContainsKey(r.Name)) ? " …" : "")
			+ ((Filter == "") ? "" : (" " + L.F($"(z celkem {_all.Length:#,0})"))) + L.F($" · načteno za {LoadTime:#,0} ms");
	}

	public void Dispose()
	{
		_loading.Cancel();
		Selected.Clear();
		_measureAll = false;
		_measureStop.Cancel();
		_watcher?.Dispose();
		_watcher = null;
		_reloadTimer.Stop();
	}

	partial void OnFilterChanged(string value)
	{
		ApplyFilter(Current?.Name);
	}
}

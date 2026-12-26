using System.Collections.Concurrent;
using Twinfile.App.Services;

namespace Twinfile.App.Tests;

public sealed class StartupTests
{
	private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

	private static string Name() => "TwinfileTest-" + Guid.NewGuid().ToString("N")[..8];

	[Theory]
	[InlineData("D:\"", "D:\\")]
	[InlineData("D:", "D:\\")]
	[InlineData("D:\\", "D:\\")]
	[InlineData("\"D:\\Moje data\"", "D:\\Moje data")]
	[InlineData("\\\\nas\\data", "\\\\nas\\data")]
	[InlineData("  ", "")]
	public void Clean_fixes_drive_roots(string argument, string expected)
	{
		Assert.Equal(expected, StartPath.Clean(argument));
	}

	[Fact]
	public void Resolve_returns_folder_or_parent_of_file()
	{
		string folder = Directory.CreateTempSubdirectory("Twinfile ž ").FullName;
		string file = Path.Combine(folder, "a.txt");
		File.WriteAllText(file, "");
		Assert.Equal(folder, StartPath.Resolve(folder));
		Assert.Equal(folder, StartPath.Resolve(file));
		Assert.Null(StartPath.Resolve(Path.Combine(folder, "neni")));
		Assert.Null(StartPath.Parse([]));
		Directory.Delete(folder, recursive: true);
	}

	[Fact]
	public void Second_start_hands_paths_to_first()
	{
		string name = Name();
		using SingleInstance? first = SingleInstance.TryAcquire(name);
		Assert.NotNull(first);
		Assert.Null(SingleInstance.TryAcquire(name));
		BlockingCollection<string?> received = new();
		Assert.True(SingleInstance.Send(name, "/příliš žluťoučký kůň", Limit));
		first.Listen(received.Add);
		Assert.True(SingleInstance.Send(name, null, Limit));
		Assert.True(received.TryTake(out string? path, Limit));
		Assert.Equal("/příliš žluťoučký kůň", path);
		Assert.True(received.TryTake(out path, Limit));
		Assert.Null(path);
	}

	[Fact]
	public void Many_starts_at_once_lose_nothing()
	{
		string name = Name();
		using SingleInstance? first = SingleInstance.TryAcquire(name);
		ConcurrentBag<string?> received = new();
		first!.Listen(received.Add);
		bool[] sent = new bool[15];
		// Vlastní vlákna a zásoba ve fondu: ve skutečnosti je každé spuštění samostatný proces,
		// tady by se 15 čekajících odesílatelů přetahovalo o pár vláken jednoho testovacího procesu.
		ThreadPool.GetMinThreads(out int workers, out int io);
		ThreadPool.SetMinThreads(Math.Max(workers, 32), io);
		List<Thread> threads = sent.Select((_, i) => new Thread(() => sent[i] = SingleInstance.Send(name, "/" + i, Limit))).ToList();
		threads.ForEach(t => t.Start());
		threads.ForEach(t => t.Join());
		Assert.All(sent, Assert.True);
		Assert.Equal(15, received.Distinct().Count());
	}

	[Fact]
	public void Send_fails_when_nothing_runs()
	{
		Assert.False(SingleInstance.Send(Name(), "/", TimeSpan.FromMilliseconds(300)));
	}

	[Fact]
	public void Name_is_free_after_exit()
	{
		string name = Name();
		SingleInstance.TryAcquire(name)!.Dispose();
		using SingleInstance? next = SingleInstance.TryAcquire(name);
		Assert.NotNull(next);
	}
}

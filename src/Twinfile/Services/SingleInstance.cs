using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Twinfile.Core.Storage;

namespace Twinfile.App.Services;

/// <summary>
/// Hlídá, aby běžela jen jedna aplikace. Další spuštění předá složku té první přes pojmenovanou rouru
/// (přístupnou jen stejnému uživateli) a skončí.
/// </summary>
public sealed class SingleInstance : IDisposable
{
	private const int MaxLength = 131072;

	private const byte Accepted = 1;

	private readonly Mutex _mutex;

	private readonly string _pipe;

	private readonly CancellationTokenSource _stop = new CancellationTokenSource();

	private readonly Lock _gate = new Lock();

	private readonly List<string?> _waiting = new List<string?>();

	private Action<string?>? _handler;

	private SingleInstance(Mutex mutex, string pipe)
	{
		_mutex = mutex;
		_pipe = pipe;
		_ = Task.Run(ListenAsync);
	}

	public static string DefaultName
	{
		get
		{
			string name = "Twinfile-" + Environment.UserName;
			if (JsonStore.CustomDirectory is { } directory)
			{
				name += "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(directory)), 0, 8);
			}
			if (!OperatingSystem.IsWindows())
			{
				// Na Linuxu má vlastní relaci každý terminál, takže by se aplikace navzájem nenašly.
				return name;
			}
			using Process process = Process.GetCurrentProcess();
			return $"{name}-{process.SessionId}";
		}
	}

	/// <summary>Vrátí null, když už aplikace pod tímhle jménem běží.</summary>
	public static SingleInstance? TryAcquire(string name)
	{
		Mutex mutex;
		try
		{
			mutex = new Mutex(initiallyOwned: false, (OperatingSystem.IsWindows() ? "Local\\" : "Global\\") + name, out bool created);
			if (!created)
			{
				mutex.Dispose();
				return null;
			}
		}
		catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
		{
			// Typicky běží jako správce a tohle spuštění ne.
			return null;
		}
		return new SingleInstance(mutex, name);
	}

	/// <summary>Předá složku běžící aplikaci. False znamená, že se to nepovedlo a má se otevřít vlastní okno.</summary>
	public static bool Send(string name, string? path, TimeSpan timeout)
	{
		try
		{
			using CancellationTokenSource cts = new CancellationTokenSource(timeout);
			return Task.Run(async () =>
			{
				while (true)
				{
					try
					{
						return await SendAsync(name, path, cts.Token);
					}
					catch (IOException)
					{
						// Opakování nevadí: stejná složka se podruhé jen vybere.
						await Task.Delay(50, cts.Token);
					}
				}
			}).GetAwaiter().GetResult();
		}
		catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException or TimeoutException)
		{
			return false;
		}
	}

	private static async Task<bool> SendAsync(string name, string? path, CancellationToken ct)
	{
		await using NamedPipeClientStream pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
		await pipe.ConnectAsync(ct);
		if (OperatingSystem.IsWindows())
		{
			// Bez toho by Windows běžícímu oknu nedovolily přijít do popředí.
			AllowSetForegroundWindow(-1);
		}
		byte[] text = Encoding.UTF8.GetBytes(path ?? "");
		await pipe.WriteAsync(BitConverter.GetBytes(text.Length), ct);
		await pipe.WriteAsync(text, ct);
		await pipe.FlushAsync(ct);
		byte[] answer = new byte[1];
		await pipe.ReadExactlyAsync(answer, ct);
		return answer[0] == Accepted;
	}

	/// <summary>Nastaví příjemce. Co přišlo dřív, dostane hned.</summary>
	public void Listen(Action<string?> handler)
	{
		lock (_gate)
		{
			_handler = handler;
			foreach (string? path in _waiting)
			{
				handler(path);
			}
			_waiting.Clear();
		}
	}

	private async Task ListenAsync()
	{
		NamedPipeServerStream? next = null;
		while (!_stop.IsCancellationRequested)
		{
			try
			{
				NamedPipeServerStream pipe = next ?? Open();
				next = null;
				try
				{
					await pipe.WaitForConnectionAsync(_stop.Token);
					// Další roura musí vzniknout dřív, než tahle zanikne, jinak by se souběžná spuštění neměla kam připojit.
					next = Open();
				}
				catch
				{
					await pipe.DisposeAsync();
					throw;
				}
				_ = Task.Run(() => HandleAsync(pipe));
			}
			catch (OperationCanceledException)
			{
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				await Task.Delay(100);
			}
		}
		if (next != null)
		{
			await next.DisposeAsync();
		}
	}

	private NamedPipeServerStream Open()
	{
		return new NamedPipeServerStream(_pipe, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
	}

	private async Task HandleAsync(NamedPipeServerStream pipe)
	{
		await using (pipe)
		{
			try
			{
				using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
				limit.CancelAfter(TimeSpan.FromSeconds(3));
				await ReceiveAsync(pipe, limit.Token);
			}
			catch (Exception ex) when (ex is IOException or OperationCanceledException)
			{
				// Druhá strana skončila uprostřed zprávy.
			}
		}
	}

	private async Task ReceiveAsync(NamedPipeServerStream pipe, CancellationToken ct)
	{
		byte[] header = new byte[4];
		await pipe.ReadExactlyAsync(header, ct);
		int length = BitConverter.ToInt32(header);
		if (length is < 0 or > MaxLength)
		{
			return;
		}
		byte[] text = new byte[length];
		await pipe.ReadExactlyAsync(text, ct);
		string? path = length == 0 ? null : Encoding.UTF8.GetString(text);
		lock (_gate)
		{
			if (_handler == null)
			{
				_waiting.Add(path);
			}
			else
			{
				_handler(path);
			}
		}
		await pipe.WriteAsync(new byte[] { Accepted }, ct);
		await pipe.FlushAsync(ct);
	}

	public void Dispose()
	{
		_stop.Cancel();
		_mutex.Dispose();
	}

	[DllImport("user32.dll")]
	private static extern bool AllowSetForegroundWindow(int processId);
}

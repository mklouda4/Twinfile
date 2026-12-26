using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Renci.SshNet;
using Twinfile.Core.Localization;
using Twinfile.Core.Operations;
using Shell = Twinfile.Core.Operations.Shell;

namespace Twinfile.Core.FileSystems;

/// <summary>Interaktivní shell na serveru. Má vlastní spojení, takže nezdržuje přenosy souborů.</summary>
public sealed class SshShell : IDisposable
{
	private readonly SshClient _client;

	private readonly ShellStream _stream;

	private int _disposed;

	/// <summary>Zpráva od Twinfile vypsaná před výstupem serveru.</summary>
	private byte[] _greeting = Array.Empty<byte>();

	/// <summary>Výstup ze serveru. Konec proudu znamená konec shellu.</summary>
	public Stream Output { get; }

	public Stream Input { get; }

	/// <summary>Důvod, proč spojení spadlo; po běžném ukončení (exit) je null.</summary>
	public string? Error { get; private set; }

	private SshShell(SshClient client, ShellStream stream)
	{
		_client = client;
		_stream = stream;
		Output = new OutputStream(this);
		Input = new InputStream(this);
		client.ErrorOccurred += (_, e) =>
		{
			if (_disposed == 0)
			{
				Error = e.Exception.Message;
				// Čtení by jinak na mrtvém spojení čekalo dál.
				_stream.Dispose();
			}
		};
	}

	internal static async Task<SshShell> OpenAsync(SftpOptions options, string? directory, CancellationToken ct)
	{
		// SSH neumí začít v zadané složce, příkaz se proto pošle, jako by ho uživatel napsal.
		bool safe = directory == null || Shell.IsSafeOnServer(directory);
		string? start = directory == null || !safe ? null : Shell.ChangeDirectoryCommand(ShellKind.Bash, directory) + "\r";
		SshClient client = await SshConnection.ConnectAsync(options, info => new SshClient(info), ct);
		try
		{
			return await Task.Run(() =>
			{
				ShellStream stream = client.CreateShellStream("xterm-256color", 80, 24, 0, 0, 65536);
				SshShell shell = new SshShell(client, stream);
				if (!safe)
				{
					shell._greeting = Encoding.UTF8.GetBytes("\u001b[33m" + L.T("Složka má v názvu zvláštní znaky, terminál proto začíná v domovské složce.") + "\u001b[0m\r\n");
				}
				if (start != null)
				{
					shell.Input.Write(Encoding.UTF8.GetBytes(start));
				}
				return shell;
			}, ct);
		}
		catch
		{
			client.Dispose();
			throw;
		}
	}

	public void Resize(int columns, int rows)
	{
		if (_disposed != 0 || columns <= 0 || rows <= 0)
		{
			return;
		}
		try
		{
			_stream.ChangeWindowSize((uint)columns, (uint)rows, 0, 0);
		}
		catch (Exception ex) when (IsClosed(ex))
		{
		}
	}

	public void Dispose()
	{
		if (Interlocked.Exchange(ref _disposed, 1) == 0)
		{
			_stream.Dispose();
			_client.Dispose();
		}
	}

	private static bool IsClosed(Exception ex)
	{
		return ex is ObjectDisposedException || ex is InvalidOperationException || ex is IOException || ex is Renci.SshNet.Common.SshException;
	}

	private abstract class PipeStream : Stream
	{
		public override bool CanRead => false;

		public override bool CanWrite => false;

		public override bool CanSeek => false;

		public override long Length => throw new NotSupportedException();

		public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

		public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

		public override void Flush()
		{
		}

		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

		public override void SetLength(long value) => throw new NotSupportedException();
	}

	private sealed class OutputStream(SshShell shell) : PipeStream
	{
		private byte[]? _farewell;

		private int _sent;

		public override bool CanRead => true;

		public override int Read(byte[] buffer, int offset, int count)
		{
			if (shell._greeting.Length > 0)
			{
				int length = Math.Min(count, shell._greeting.Length);
				shell._greeting.AsSpan(0, length).CopyTo(buffer.AsSpan(offset));
				shell._greeting = shell._greeting[length..];
				return length;
			}
			if (_farewell == null)
			{
				int read = 0;
				try
				{
					read = shell._stream.Read(buffer, offset, count);
				}
				catch (Exception ex) when (IsClosed(ex))
				{
				}
				if (read > 0 || count == 0)
				{
					return read;
				}
				string text = shell.Error == null ? "" : "\r\n\u001b[31m" + L.F($"Spojení se serverem se přerušilo: {shell.Error}") + "\u001b[0m\r\n";
				_farewell = Encoding.UTF8.GetBytes(text);
			}
			int rest = Math.Min(count, _farewell.Length - _sent);
			_farewell.AsSpan(_sent, rest).CopyTo(buffer.AsSpan(offset));
			_sent += rest;
			return rest;
		}
	}

	private sealed class InputStream(SshShell shell) : PipeStream
	{
		public override bool CanWrite => true;

		public override void Write(byte[] buffer, int offset, int count)
		{
			try
			{
				shell._stream.Write(buffer, offset, count);
				shell._stream.Flush();
			}
			catch (Exception ex) when (IsClosed(ex))
			{
				// Konec spojení se hlásí na výstupu; klávesy napsané do mrtvého terminálu se zahodí.
			}
		}
	}
}

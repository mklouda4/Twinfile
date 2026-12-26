using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Porta.Pty;
using Twinfile.Core.FileSystems;

namespace Twinfile.App.Services;

/// <summary>Předává shell na serveru ovládacímu prvku terminálu, jako by šlo o místní proces.</summary>
public sealed class SshPty : IPtyConnection
{
	private readonly SshShell _shell;

	private readonly ManualResetEventSlim _exited = new ManualResetEventSlim();

	private int _reported;

	public Stream ReaderStream { get; }

	public Stream WriterStream => _shell.Input;

	public int Pid => 0;

	public int ExitCode => 0;

	/// <summary>Spojení spadlo; terminál má zůstat otevřený, ať jde přečíst proč.</summary>
	public bool Failed => _shell.Error != null;

	/// <summary>Konec shellu nebo spojení; může přijít z libovolného vlákna.</summary>
	public event Action? Exited;

	/// <summary>Nevyvolává se: argumenty události umí vytvořit jen knihovna Porta.Pty. Místo ní je <see cref="Exited"/>.</summary>
	event EventHandler<PtyExitedEventArgs>? IPtyConnection.ProcessExited
	{
		add { }
		remove { }
	}

	public SshPty(SshShell shell)
	{
		_shell = shell;
		ReaderStream = new Reader(this);
	}

	public bool WaitForExit(int milliseconds) => _exited.Wait(milliseconds);

	public void Resize(int cols, int rows)
	{
		// Mrtvé spojení nesmí zaseknout okno.
		Task.Run(() => _shell.Resize(cols, rows));
	}

	public void Kill()
	{
		Dispose();
	}

	public void Dispose()
	{
		Task.Run(_shell.Dispose);
		ReportExit();
	}

	private void ReportExit()
	{
		if (Interlocked.Exchange(ref _reported, 1) == 0)
		{
			_exited.Set();
			Exited?.Invoke();
		}
	}

	private sealed class Reader(SshPty owner) : Stream
	{
		private readonly Stream _inner = owner._shell.Output;

		public override bool CanRead => true;

		public override bool CanSeek => false;

		public override bool CanWrite => false;

		public override long Length => throw new NotSupportedException();

		public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

		public override int Read(byte[] buffer, int offset, int count)
		{
			int read = _inner.Read(buffer, offset, count);
			if (read == 0 && count > 0)
			{
				owner.ReportExit();
			}
			return read;
		}

		public override void Flush()
		{
		}

		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

		public override void SetLength(long value) => throw new NotSupportedException();

		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	}
}

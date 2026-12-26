using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Twinfile.Core.Git;

public static class GitClient
{
	public static async Task<GitSnapshot?> StatusAsync(string directory, CancellationToken ct = default(CancellationToken))
	{
		string root = await RunAsync(directory, ct, "rev-parse", "--show-toplevel");
		if (root == null)
		{
			return null;
		}
		root = root.TrimEnd(new char[2] { '\r', '\n' });
		string text = await RunAsync(root, ct, "status", "--porcelain=v2", "--branch", "-z");
		return (text == null) ? null : GitSnapshot.Parse(root, text);
	}

	private static async Task<string?> RunAsync(string directory, CancellationToken ct, params string[] args)
	{
		ProcessStartInfo processStartInfo = new ProcessStartInfo("git")
		{
			WorkingDirectory = directory,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
			CreateNoWindow = true,
			StandardOutputEncoding = Encoding.UTF8
		};
		processStartInfo.ArgumentList.Add("-c");
		processStartInfo.ArgumentList.Add("core.fsmonitor=false");
		foreach (string item in args)
		{
			processStartInfo.ArgumentList.Add(item);
		}
		processStartInfo.Environment["GIT_OPTIONAL_LOCKS"] = "0";
		processStartInfo.Environment["GIT_TERMINAL_PROMPT"] = "0";
		try
		{
			using Process process = Process.Start(processStartInfo);
			_ = 1;
			try
			{
				Task<string> output = process.StandardOutput.ReadToEndAsync(ct);
				Task<string> task = process.StandardError.ReadToEndAsync(ct);
				Task<string>[] buffer = new Task<string>[2];
				buffer[0] = output;
				buffer[1] = task;
				await Task.WhenAll<string>(buffer);
				await process.WaitForExitAsync(ct);
				return (process.ExitCode == 0) ? output.Result : null;
			}
			catch (OperationCanceledException)
			{
				try
				{
					process.Kill(entireProcessTree: true);
				}
				catch (InvalidOperationException)
				{
				}
				throw;
			}
		}
		catch (Win32Exception)
		{
			return null;
		}
	}
}

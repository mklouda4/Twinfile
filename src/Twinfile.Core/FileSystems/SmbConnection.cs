using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Twinfile.Core.Localization;

namespace Twinfile.Core.FileSystems;

public static class SmbConnection
{
	[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
	private struct NetResource
	{
		public int Scope;

		public int Type;

		public int DisplayType;

		public int Usage;

		public string? LocalName;

		public string RemoteName;

		public string? Comment;

		public string? Provider;
	}

	[DllImport("mpr.dll", CharSet = CharSet.Unicode)]
	private static extern int WNetAddConnection2W(ref NetResource resource, string? password, string? user, int flags);

	public static Task ConnectAsync(string uncPath, string? user, string? password)
	{
		return Task.Run(() =>
		{
			if (!OperatingSystem.IsWindows())
			{
				throw new PlatformNotSupportedException(L.T("Na Linuxu připoj sdílení přes mount.cifs a otevři ho jako složku."));
			}
			string[] array = uncPath.Trim('\\').Split('\\');
			if (!uncPath.StartsWith("\\\\", StringComparison.Ordinal) || array.Length < 2)
			{
				throw new ArgumentException(L.T("Zadej cestu ve tvaru \\\\server\\sdílení."));
			}
			NetResource resource = new NetResource
			{
				Type = 1,
				RemoteName = "\\\\" + array[0] + "\\" + array[1]
			};
			int num = WNetAddConnection2W(ref resource, password, user, 0);
			if (num != 0)
			{
				throw new Win32Exception(num);
			}
		});
	}
}

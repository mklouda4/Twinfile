using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Twinfile.Core.Storage;

public static class Secrets
{
	private struct Blob
	{
		public int Size;

		public unsafe byte* Data;
	}

	public static bool CanStore => OperatingSystem.IsWindows();

	[DllImport("crypt32.dll", SetLastError = true)]
	private unsafe static extern int CryptProtectData(Blob* input, char* description, Blob* entropy, void* reserved, void* prompt, int flags, Blob* output);

	[DllImport("crypt32.dll", SetLastError = true)]
	private unsafe static extern int CryptUnprotectData(Blob* input, char** description, Blob* entropy, void* reserved, void* prompt, int flags, Blob* output);

	[DllImport("kernel32.dll")]
	private unsafe static extern nint LocalFree(void* memory);

	public static string Protect(string secret)
	{
		return Convert.ToBase64String(Transform(Encoding.UTF8.GetBytes(secret), protect: true));
	}

	public static string Unprotect(string value)
	{
		return Encoding.UTF8.GetString(Transform(Convert.FromBase64String(value), protect: false));
	}

	private unsafe static byte[] Transform(byte[] data, bool protect)
	{
		if (!CanStore)
		{
			throw new PlatformNotSupportedException();
		}
		// Z prázdného pole by byl nulový ukazatel a ten Windows odmítnou.
		fixed (byte* data2 = data.Length == 0 ? new byte[1] : data)
		{
			Blob blob = new Blob
			{
				Size = data.Length,
				Data = data2
			};
			Blob blob2 = default;
			if ((protect ? CryptProtectData(&blob, null, null, null, null, 1, &blob2) : CryptUnprotectData(&blob, null, null, null, null, 1, &blob2)) == 0)
			{
				throw new Win32Exception();
			}
			try
			{
				return new ReadOnlySpan<byte>(blob2.Data, blob2.Size).ToArray();
			}
			finally
			{
				LocalFree(blob2.Data);
			}
		}
	}
}

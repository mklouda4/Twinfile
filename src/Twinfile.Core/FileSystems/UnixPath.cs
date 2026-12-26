namespace Twinfile.Core.FileSystems;

public static class UnixPath
{
	public static string Combine(string directory, string name)
	{
		if (!directory.EndsWith('/'))
		{
			return directory + "/" + name;
		}
		return directory + name;
	}

	public static string? GetParent(string path)
	{
		string text = path.TrimEnd('/');
		if (text.Length == 0)
		{
			return null;
		}
		int num = text.LastIndexOf('/');
		if (num > 0)
		{
			return text.Substring(0, num);
		}
		return "/";
	}

	public static string GetName(string path)
	{
		string text;
		int num = (text = path.TrimEnd('/')).LastIndexOf('/') + 1;
		return text.Substring(num, text.Length - num);
	}
}

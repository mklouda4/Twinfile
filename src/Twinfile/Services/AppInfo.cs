using System.Reflection;

namespace Twinfile.App.Services;

public static class AppInfo
{
	public static readonly string Version = typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
}

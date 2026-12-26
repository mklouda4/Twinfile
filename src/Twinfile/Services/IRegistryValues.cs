using System;
using Microsoft.Win32;

namespace Twinfile.App.Services;

/// <summary>Textové hodnoty v HKEY_CURRENT_USER. Prázdné jméno hodnoty je „(Výchozí)“.</summary>
public interface IRegistryValues
{
	string? Read(string key, string name);

	void Write(string key, string name, string value);

	void Remove(string key, string name);

	void RemoveKey(string key);
}

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class CurrentUserRegistry : IRegistryValues
{
	public string? Read(string key, string name)
	{
		using RegistryKey? opened = Registry.CurrentUser.OpenSubKey(key);
		return opened?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
	}

	public void Write(string key, string name, string value)
	{
		using RegistryKey opened = Registry.CurrentUser.CreateSubKey(key);
		opened.SetValue(name, value, RegistryValueKind.String);
	}

	public void Remove(string key, string name)
	{
		using RegistryKey? opened = Registry.CurrentUser.OpenSubKey(key, writable: true);
		opened?.DeleteValue(name, throwOnMissingValue: false);
	}

	public void RemoveKey(string key)
	{
		Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
	}
}

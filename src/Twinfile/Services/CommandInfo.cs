namespace Twinfile.App.Services;

public sealed record CommandInfo(string Id, ShortcutScope Scope, string Name, string Default);

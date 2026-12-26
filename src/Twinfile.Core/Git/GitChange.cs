namespace Twinfile.Core.Git;

/// <param name="Path">Cesta od kořene repozitáře s lomítky; nová složka končí lomítkem.</param>
/// <param name="OldPath">Původní cesta přejmenovaného souboru.</param>
/// <param name="InWorkTree">Změna ještě není celá připravená ke commitu (staged).</param>
public sealed record GitChange(string Path, string? OldPath, GitState State, bool InWorkTree);

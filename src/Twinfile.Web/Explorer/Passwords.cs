using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Twinfile.Core.Storage;

namespace Twinfile.Web.Explorer;

/// <summary>
/// Šifrování uložených hesel k serverům. Na vlastním počítači ho dělají Windows, aby web přečetl i připojení z desktopu.
/// Na serveru klíč, který leží ve stejném svazku jako klíče k přihlašovací cookie.
/// </summary>
public sealed class Passwords(IDataProtectionProvider? keys = null)
{
    private readonly IDataProtector? _protector = keys?.CreateProtector("Twinfile.Servers");

    public bool CanStore => _protector != null || Secrets.CanStore;

    public string Protect(string secret) => _protector?.Protect(secret) ?? Secrets.Protect(secret);

    /// <summary>Uložené heslo, nebo null, když klíč k němu už není. Web se na něj pak zeptá.</summary>
    public string? Unprotect(string value)
    {
        try
        {
            return _protector == null ? Secrets.Unprotect(value) : _protector.Unprotect(value);
        }
        catch (CryptographicException) when (_protector != null)
        {
            return null;
        }
    }
}

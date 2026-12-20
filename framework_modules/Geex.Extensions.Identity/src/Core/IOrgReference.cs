namespace Geex.Extensions.Identity.Core;

internal interface IOrgReference
{
    bool ReferencesAny(string? tenantCode, string[] orgCodes);
}

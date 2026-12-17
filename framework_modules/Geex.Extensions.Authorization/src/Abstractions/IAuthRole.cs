using Geex.MultiTenant;

namespace Geex.Extensions.Authorization;

/// <summary>Role subject exposed to authorization through the current unit of work's data filters.</summary>
public interface IAuthRole : ITenantFilteredEntity
{
    bool IsEnabled { get; }
}

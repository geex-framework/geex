using MediatX;

namespace Geex.Extensions.Requests.MultiTenant;

public record SetTenantAvailabilityRequest(string Code, bool IsEnabled, string Version) : IRequest<bool>;

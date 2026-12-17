using MediatX;

namespace Geex.Extensions.Requests.MultiTenant;

public record SetTenantAvailabilityRequest(string Code, bool IsEnabled) : IRequest<bool>;

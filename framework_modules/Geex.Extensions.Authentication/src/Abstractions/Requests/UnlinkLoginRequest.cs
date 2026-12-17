using MediatX;

namespace Geex.Extensions.Authentication.Requests;

public record UnlinkLoginRequest(string Id, string Password) : IRequest<bool>;

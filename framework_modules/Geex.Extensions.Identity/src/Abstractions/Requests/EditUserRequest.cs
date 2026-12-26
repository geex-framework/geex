using System.Collections.Generic;
using Geex.Extensions.Authentication;
using MediatX;
using HotChocolate;

namespace Geex.Extensions.Identity.Requests
{
    public record EditUserRequest : IRequest<IUser>
    {
        public string Id { get; set; }
        public required string Revision { get; init; }
        public Optional<bool?> IsEnable { get; set; }
        public Optional<string?> DeactivationDate { get; set; }
        public Optional<string?> Email { get; set; }
        public Optional<List<string>?> RoleIds { get; set; }
        public Optional<List<OrganizationReference>?> Organizations { get; set; }
        public Optional<string?> AvatarFileId { get; set; }
        public Optional<List<UserClaim>?> Claims { get; set; }
        public Optional<string?> PhoneNumber { get; set; }
        public Optional<string?> Nickname { get; set; }
    }
}

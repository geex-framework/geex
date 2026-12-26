using HotChocolate;
using MediatX;

namespace Geex.Extensions.Identity.Requests
{
    public record UpdateOrgRequest : IRequest<IOrg>
    {
        public string Id { get; set; }
        public required string Revision { get; init; }
        public Optional<string?> Name { get; set; }
        public Optional<string?> Code { get; set; }
        public Optional<OrgTypeEnum?> OrgType { get; set; }

        public static UpdateOrgRequest New(string id, string revision, Optional<string?> name = default, Optional<string?> code = default, Optional<OrgTypeEnum?> orgType = default)
        {
            return new UpdateOrgRequest
            {
                Id = id,
                Revision = revision,
                Name = name,
                Code = code,
                OrgType = orgType
            };
        }
    }
}

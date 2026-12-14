using HotChocolate;
using MediatX;

namespace Geex.Extensions.Identity.Requests
{
    public record UpdateRoleRequest : IRequest<IRole>
    {
        public string Id { get; set; }
        public Optional<string?> Name { get; set; }
        public Optional<string?> Code { get; set; }
        public Optional<string?> Description { get; set; }
        public Optional<bool?> IsDefault { get; set; }
        public Optional<bool?> IsStatic { get; set; }
        public Optional<bool?> IsEnabled { get; set; }

        public static UpdateRoleRequest New(string id, Optional<string?> name = default, Optional<string?> code = default, Optional<string?> description = default, Optional<bool?> isDefault = default, Optional<bool?> isStatic = default, Optional<bool?> isEnabled = default)
        {
            return new UpdateRoleRequest
            {
                Id = id,
                Name = name,
                Code = code,
                Description = description,
                IsDefault = isDefault,
                IsStatic = isStatic,
                IsEnabled = isEnabled
            };
        }
    }
}

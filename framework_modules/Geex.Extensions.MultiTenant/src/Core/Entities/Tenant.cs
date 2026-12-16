using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Requests.MultiTenant;
using Geex.MultiTenant;
using Geex.Storage;
using Geex.Validation;

namespace Geex.Extensions.MultiTenant.Core.Aggregates.Tenants
{
    public partial class Tenant : Entity<Tenant>, ITenant
    {
        internal const string DuplicateCodeMessage = "租户编码已存在";

        public Tenant(CreateTenantRequest request, IUnitOfWork? uow = default)
        {
            Code = request.Code;
            Name = request.Name;
            ExternalInfo = request.ExternalInfo;
            IsEnabled = true;
            uow?.Attach(this);
        }

        public string Code { get; set; }
        public string Name { get; set; }
        public bool IsEnabled
        {
            get;
            set
            {
                if (field != value && DbContext != null)
                    SessionStamp = Guid.NewGuid().ToString("N");
                field = value;
            }
        }
        public JsonNode? ExternalInfo { get; set; }

        [HotChocolate.GraphQLIgnore]
        public string? SessionStamp { get; private set; }


        public override Task<ValidationResult> Validate(CancellationToken cancellation = default)
        {
            if (string.IsNullOrWhiteSpace(Code))
                return Task.FromResult(new ValidationResult("Invalid tenant code", [nameof(Code)]));

            if (string.IsNullOrWhiteSpace(Name))
                return Task.FromResult(new ValidationResult("Invalid tenant name", [nameof(Name)]));

            if (ModifiedOn == default && Uow != null && Uow.Query<Tenant>().Any(x => x.Code == Code && x.Id != Id))
                return Task.FromResult(new ValidationResult(DuplicateCodeMessage, [nameof(Code)]));

            return Task.FromResult(ValidationResult.Success);
        }
    }
}

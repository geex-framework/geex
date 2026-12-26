using System;
using System.Linq;
using Geex.Extensions.MultiTenant.Api;
using Geex.Extensions.MultiTenant.Core.Aggregates.Tenants;
using Geex.MultiTenant;
using Volo.Abp;

namespace Geex.Extensions.MultiTenant.Core
{
    public class CurrentTenant(ICurrentTenantResolver resolver, IUnitOfWork uow) : ICurrentTenant
    {
        private string? _tenantCode;
        private ITenant? _detail;

        public string? Code => _tenantCode ?? resolver.Resolve();

        public ITenant? Detail
        {
            get
            {
                var code = Code;
                if (string.IsNullOrEmpty(code)) return null;
                if (_detail?.Code != code)
                    _detail = uow.Query<Tenant>().FirstOrDefault(x => x.Code == code);
                return _detail;
            }
        }

        public virtual IDisposable Change(string? tenantCode)
        {
            var previous = (_tenantCode, _detail);
            _tenantCode = tenantCode;
            _detail = null;
            return new DisposeAction(() => (_tenantCode, _detail) = previous);
        }
    }
}

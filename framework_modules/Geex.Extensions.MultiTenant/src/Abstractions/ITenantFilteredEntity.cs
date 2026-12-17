using System;

using Geex.Storage;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using MongoDB.Entities.Interceptors;

namespace Geex.MultiTenant
{
    /// <summary>
    /// 租户过滤标记接口, 被标记的实体将默认参与租户过滤
    /// </summary>
    public interface ITenantFilteredEntity : IAttachIntercepted, IEntity
    {
        /// <summary>
        /// 宿主记录的租户编码可以为空串/null 或缺失. 默认挂接仅为新建实体填入当前租户编码.
        /// </summary>
        public string? TenantCode { get; [Obsolete(message: "框架会自动维护租户编码, 请勿直接set.", error: true)] set; }

        void IAttachIntercepted.InterceptOnAttached()
        {
            // 新实体可能预先分配 Id. 跨工作单元附加已保存实体时, 当前上下文可能尚无快照.
            if (ModifiedOn != default || DbContext.DbDataCache[this.GetType()].ContainsKey(Id)) return;

            (this as ITenantFilteredEntity).SetTenant(this.DbContext.ServiceProvider.GetService<ICurrentTenant>()?.Code);
        }

        /// <summary>
        /// 设置租户信息<br/>
        /// </summary>
        /// <param name="code"></param>
        [Obsolete("geex 会自动处理租户编码, 绝大多数情况不需要手动设置租户信息")]
        public void SetTenant(string? code)
        {
            var type = this.GetType();
            var property = type.GetProperty(nameof(TenantCode));
            if (property == null || property.CanWrite == false)
            {
                throw new BusinessException(GeexExceptionType.OnPurpose, message: $"{nameof(ITenantFilteredEntity)}.{nameof(TenantCode)}必须拥有直接的setter.");
            }

            var oldTenantCode = property.GetValue(this);
            if (oldTenantCode == "" || oldTenantCode == null)
            {
                property.SetValue(this, code);
            }
            else
            {
                DbContext?.ServiceProvider?.GetService<ILogger<ITenantFilteredEntity>>()?.LogErrorWithData("尝试修改已有的TenantCode!", new { EntityName = type.Name, OldTenantCode = oldTenantCode, NewTenantCode = code });
            }
        }
    }
}

namespace Geex.Extensions.MultiTenant.Api
{
    /// <summary>
    /// 租户解析器
    /// </summary>
    public interface ICurrentTenantResolver
    {
        /// <summary>
        /// 已认证普通账号使用身份声明, 其他请求依次读取查询参数/请求头/Cookie 中的 __tenant.
        /// </summary>
        /// <returns></returns>
        string? Resolve();
    }
}

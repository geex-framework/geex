using System.Linq;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.Messaging.Core.Entities;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;

namespace Geex.Extensions.Messaging.Core;

internal static class MessageAccess
{
    internal static async Task<IQueryable<Message>> ManageableMessages(this IUnitOfWork work)
    {
        var user = work.ServiceProvider.GetRequiredService<ICurrentUser>();
        var tenant = work.ServiceProvider.GetService<ICurrentTenant>()?.Code;
        var messages = work.Query<Message>();
        if (user.IsSuperAdmin && string.IsNullOrEmpty(tenant)) return messages;

        var id = string.IsNullOrEmpty(user.UserId) ? null : user.UserId;
        // 历史消息可能未记录租户, 授予管理权限后仍仅由原作者维护这些记录.
        messages = string.IsNullOrEmpty(tenant)
            ? messages.Where(message => string.IsNullOrEmpty(message.TenantCode))
            : messages.Where(message => message.TenantCode == tenant ||
                string.IsNullOrEmpty(message.TenantCode) && message.FromUserId == id);

        // AddMediatR 按底层接口注册处理器, 消息模块也可在未装配授权模块的宿主中使用.
        if (user.IsSuperAdmin || id != null && work.ServiceProvider.GetRequiredService<IServiceProviderIsService>()
                .IsService(typeof(MediatR.IRequestHandler<CheckSubjectPermissionRequest, bool>)) &&
            await work.Request(new CheckSubjectPermissionRequest(id, MessagingPermission.Manage)))
            return messages;
        return messages.Where(message => message.FromUserId == id);
    }

    internal static async Task<Message> RequireManagedMessage(this IUnitOfWork work, string id)
        => (await work.ManageableMessages()).FirstOrDefault(message => message.Id == id)
           ?? throw new BusinessException(GeexExceptionType.NotFound, message: "消息不存在或不可访问.");
}

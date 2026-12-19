using System.Linq;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.Messaging.Core.Entities;
using Microsoft.Extensions.DependencyInjection;

namespace Geex.Extensions.Messaging.Core;

internal static class MessageAccess
{
    internal static async Task<IQueryable<Message>> ManageableMessages(this IUnitOfWork work)
    {
        var user = work.ServiceProvider.GetRequiredService<ICurrentUser>();
        var messages = work.Query<Message>();
        var id = string.IsNullOrEmpty(user.UserId) ? null : user.UserId;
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

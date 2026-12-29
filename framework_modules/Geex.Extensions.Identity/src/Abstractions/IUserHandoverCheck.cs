using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Geex.Extensions.Identity;

/// <summary>业务模块按当前操作者的数据范围汇总待交接事项. 检查仅作提示, 不参与停用事务.</summary>
public interface IUserHandoverCheck
{
    Task<IReadOnlyList<UserHandoverItem>> CheckAsync(IUser user, CancellationToken cancellationToken);
}

/// <param name="Label">Identity.user.handoverLabels 中的词条键. 未注册的业务标签按原文显示.</param>
/// <param name="Count">当前操作者可见的待交接事项数.</param>
public sealed record UserHandoverItem(string Label, int Count);

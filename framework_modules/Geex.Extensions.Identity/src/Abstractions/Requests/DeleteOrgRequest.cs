using MediatX;

namespace Geex.Extensions.Identity.Requests;

/// <param name="Ids">用户选中的组织 ID.</param>
/// <param name="ExpectedIds">经用户确认的完整删除范围, 包括选中组织和全部下级.</param>
public sealed record DeleteOrgRequest(string[] Ids, string[] ExpectedIds) : IRequest<bool>;

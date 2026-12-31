using MediatX;

namespace Geex.Extensions.Identity.Requests;

/// <param name="Targets">用户选中的组织及审阅版本.</param>
/// <param name="ExpectedIds">经用户确认的完整删除范围, 包括选中组织和全部下级.</param>
public sealed record DeleteOrgRequest(RevisionTarget[] Targets, string[] ExpectedIds) : IRequest<bool>;

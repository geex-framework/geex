using HotChocolate.Execution;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;

namespace Geex.Tests.SchemaTests;

[Collection(nameof(TestsCollection))]
public sealed class QueryFieldsTests(TestApplicationFactory factory) : TestsBase(factory)
{
    [Theory]
    [InlineData("QueryApprovalFlowRequest", "activeAuditUserId,stakeholderUserId", "activeNode,stakeholders")]
    [InlineData("ApprovalFlowFilterInput", "name,tags,creatorUserId,status,canEdit,canEditForm", "nodes,stakeholders,creatorUser,activeNode,associatedEntity,associatedEntitySummary,rejectTargetNodeIds")]
    [InlineData("ApprovalFlowSortInput", "createdOn,activeIndex,status", "activeNode,creatorUser,canEdit,canEditForm,associatedEntity,associatedEntitySummary")]
    [InlineData("ApprovalFlowTemplateFilterInput", "creatorUserId,nodes", "creatorUser")]
    [InlineData("ApprovalFlowTemplateSortInput", "creatorUserId,name", "creatorUser")]
    [InlineData("IOrgFilterInput", "code,name,orgType,parentOrgCode", "parentOrg,allParentOrgs")]
    [InlineData("IRoleFilterInput", "id,code", "users")]
    [InlineData("IMessageFilterInput", "id,title,messageType,time,createdOn", "toUserIds,content,meta")]
    [InlineData("IPaymentFilterInput", "clientSn,status,remainingRefundableAmount", "managedByOrder")]
    [InlineData("ITenantFilterInput", "code,name,isEnabled", "externalInfo")]
    [InlineData("JobStateFilterInput", "id,jobName", "executionHistories")]
    [InlineData("AuditLogSortInput", "createdOn,isSuccess", "variables,result")]
    public async Task QueryInputsExposeDeclaredFields(string input, string supported, string unsupported)
    {
        var executor = await RootService.GetRequiredService<IRequestExecutorResolver>().GetRequestExecutorAsync();
        var fields = executor.Schema.GetType<InputObjectType>(input).Fields.Select(x => x.Name).ToArray();
        Assert.All(supported.Split(','), name => Assert.Contains(name, fields));
        Assert.All(unsupported.Split(','), name => Assert.DoesNotContain(name, fields));
    }
}

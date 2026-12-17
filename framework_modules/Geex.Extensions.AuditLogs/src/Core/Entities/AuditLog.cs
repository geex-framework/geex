using System.Text.Json.Nodes;
using Geex.MultiTenant;
using Geex.Storage;

namespace Geex.Extensions.AuditLogs.Core.Entities
{
    public partial class AuditLog : Entity<AuditLog>, ITenantFilteredEntity
    {
        public OperationType OperationType { get; set; }
        public string? TraceId { get; set; }
        public string? OperationName { get; set; }
        public string? Operation { get; set; }
        public JsonNode? Variables { get; set; }
        public JsonNode? Result { get; set; }
        public bool IsSuccess { get; set; }
        public string? OperatorId { get; set; }

        // 匿名登录时操作人为空, 登录归属来自认证成功签发的会话.
        [HotChocolate.GraphQLIgnore]
        public string? LoginUserId { get; set; }
        [HotChocolate.GraphQLIgnore]
        public LoginProviderEnum? LoginProvider { get; set; }

        /// <inheritdoc />
        public string? TenantCode { get; set; }

        public string? ClientIp { get; set; }
    }
}

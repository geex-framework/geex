using Geex.Extensions.ApprovalFlows;
using Geex.Storage;

namespace Geex.Tests.SchemaTests.TestEntities
{
    public class ApproveEntity : Entity<ApproveEntity>, IApproveEntity, global::MongoDB.Entities.IRevisioned
    {
        public string Revision { get; set; } = "";

        /// <inheritdoc />
        public ApproveStatus ApproveStatus { get; set; }

        /// <inheritdoc />
        public string? ApproveRemark { get; set; }

        /// <inheritdoc />
        public bool Submittable { get; }
    }
}

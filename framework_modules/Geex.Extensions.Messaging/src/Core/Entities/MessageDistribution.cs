using Geex.Validation;
using System.Threading;
using System.Threading.Tasks;
using Geex.MultiTenant;
using Geex.Storage;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;

namespace Geex.Extensions.Messaging.Core.Entities
{
    public class MessageDistribution : Entity<MessageDistribution>, ITenantFilteredEntity
    {
        public class MessageDistributionBsonConfig : BsonConfig<MessageDistribution>
        {
            protected override void Map(BsonClassMap<MessageDistribution> map, BsonIndexConfig<MessageDistribution> indexes)
            {
                map.AutoMap();
                indexes.MapEntityDefaultIndex();
                indexes.MapIndex(x => x.Ascending(d => d.TenantCode).Ascending(d => d.MessageId).Ascending(d => d.ToUserId),
                    options => options.Unique = true);
            }
        }

        public MessageDistribution(string messageId, string toUserId)
        {
            this.MessageId = messageId;
            this.ToUserId = toUserId;
        }

        public string? TenantCode { get; set => field = value ?? string.Empty; } = string.Empty;
        public string ToUserId { get; set; }
        public string MessageId { get; set; }
        /// <summary>
        /// 是否已读
        /// bug: 未读消息最好放入redis, 避免全表遍历
        /// </summary>
        public bool IsRead { get; set; }
        public override async Task<ValidationResult> Validate(CancellationToken cancellation = default)
        {
            return ValidationResult.Success;
        }
    }
}

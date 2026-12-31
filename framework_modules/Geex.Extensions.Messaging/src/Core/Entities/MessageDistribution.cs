using System;
using MongoDB.Entities;
using MongoDB.Entities.Interceptors;
using Geex.Validation;
using System.Threading;
using System.Threading.Tasks;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using Geex.Storage;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;

namespace Geex.Extensions.Messaging.Core.Entities
{
    // pims 口径：不实现 ITenantFilteredEntity（同 Message.cs 注释），按 ToUserId 精确收件人隔离；
    // TenantCode 仅作归属标签与唯一索引组成，公共投递为空串（V11 启动自检禁止 null）。
    public class MessageDistribution : Entity<MessageDistribution>, ISaveIntercepted, IAttachIntercepted
    {
        // Attach 时兜底打标（正常路径由 Message.Distribute 显式继承正文租户标签，此处仅兜底直接创建场景）。
        void IAttachIntercepted.InterceptOnAttached()
        {
            if (ModifiedOn != default) return;
            TenantCode ??= DbContext.ServiceProvider.GetService<ICurrentTenant>()?.Code ?? string.Empty;
        }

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
        public bool IsRead { get; set; }

        // A missing generation denotes only the first delivery of this unique row.
        public string? Generation { get; private set; }

        internal void Redeliver()
        {
            IsRead = false;
            Generation = Guid.NewGuid().ToString("N");
        }

        Task ISaveIntercepted.InterceptOnSave(IEntityBase? originalValue, TrackedSaveContext context)
        {
            if (originalValue is MessageDistribution original)
                context.AddUpdateFilter(Builders<MessageDistribution>.Filter.Where(x =>
                    x.Generation == original.Generation && x.IsRead == original.IsRead));
            return Task.CompletedTask;
        }

        public override async Task<ValidationResult> Validate(CancellationToken cancellation = default)
        {
            return ValidationResult.Success;
        }
    }
}

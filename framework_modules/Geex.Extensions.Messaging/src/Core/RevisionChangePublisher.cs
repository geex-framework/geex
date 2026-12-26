using System;
using System.Threading;
using Geex.ClientNotification;
using Geex.Extensions.Messaging.ClientNotification;
using Geex.MultiTenant;
using Geex.Storage;
using HotChocolate.Subscriptions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Entities;

namespace Geex.Extensions.Messaging.Core;

internal sealed class RevisionChangePublisher : IRevisionChangePublisher
{
    public void Enlist(DbContext work, IRevisioned entity)
    {
        var tenant = entity switch
        {
            ITenant => null, // 启停预览由宿主维护, 影响范围也可能由租户内的写入改变.
            ITenantFilteredEntity scoped => scoped.TenantCode,
            _ => work.ServiceProvider.GetService<ICurrentTenant>()?.Code,
        };
        var topic = ClientNotifySubscription.Changes(tenant);
        var type = entity.GetType().Name;
        // 同租户的订阅者可见范围可能不同. 仅提示重查, 不广播记录标识/版本/内容.
        work.AfterCommit((typeof(RevisionChangePublisher), topic, type), async () =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var sender = work.ServiceProvider.GetService<ITopicEventSender>();
            if (sender == null) return;
            var notice = new DataChangeClientNotify(DataChangeType.FromValue(type));
            await sender.SendAsync(topic, ClientNotifyEnvelope.From(notice), timeout.Token);
        });
    }
}

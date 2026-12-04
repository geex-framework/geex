using System;

using Geex.Storage;

using MongoDB.Bson.Serialization;
using MongoDB.Driver;

namespace Geex.Extensions.BackgroundJob.Gql.Types;

public class JobExecutionHistory : Entity<JobExecutionHistory>
{
    public string JobName { get; set; }
    /// <summary>
    /// 任务归属分组（任务实现类的完整命名空间，如 Kufosoft.Pims.AiManagement.Core.Jobs），存量历史数据无此字段，反序列化为 null
    /// </summary>
    public string? JobGroup { get; set; }
    public DateTimeOffset ExecutionStartTime { get; set; }
    public DateTimeOffset? ExecutionEndTime { get; set; }
    public bool IsSuccess { get; set; }
    public string? Message { get; set; }
    public class JobExecutionHistoryGqlConfig : GqlConfig.Object<JobExecutionHistory>
    {

    }

    public class JobExecutionHistoryBsonConfig : BsonConfig<JobExecutionHistory>
    {
        /// <inheritdoc />
        protected override void Map(BsonClassMap<JobExecutionHistory> map, BsonIndexConfig<JobExecutionHistory> indexConfig)
        {
            map.AutoMap();
            indexConfig.MapEntityDefaultIndex();
            indexConfig.MapIndex(x => x.Descending(o => o.ExecutionStartTime));
            indexConfig.MapIndex(x => x.Descending(o => o.ExecutionEndTime));
            indexConfig.MapIndex(x => x.Hashed(o => o.JobName));
            indexConfig.MapIndex(x => x.Ascending(o => o.JobName).Descending(o => o.ExecutionStartTime));
        }
    }
}

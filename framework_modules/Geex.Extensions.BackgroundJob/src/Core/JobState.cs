using System;
using System.Linq;

using Geex.Extensions.BackgroundJob.Gql.Types;
using Geex.Storage;

namespace Geex.Extensions.BackgroundJob;

public partial class JobState : Entity<JobState>, IJobState
{
    public string JobName { get; set; }
    public string Cron { get; set; }
    public DateTimeOffset? LastExecutionTime { get; set; }
    public DateTimeOffset? NextExecutionTime { get; set; }

    /// <inheritdoc />
    public IQueryable<JobExecutionHistory> ExecutionHistories => LazyQuery(() => ExecutionHistories).OrderByDescending(x => x.ExecutionStartTime);

    public JobState()
    {
        ConfigLazyQuery(x => x.ExecutionHistories, history => history.JobName == JobName, states => history => states.SelectList(x => x.JobName).Contains(history.JobName));
    }
}

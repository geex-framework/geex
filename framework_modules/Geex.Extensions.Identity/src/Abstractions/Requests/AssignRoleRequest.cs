using System.Collections.Generic;
using System.Linq;
using MediatX;

namespace Geex.Extensions.Identity.Requests
{
    public record AssignRoleRequest : IRequest<bool>
    {
        public List<RevisionTarget> Targets { get; set; } = [];
        public List<string> Roles { get; set; }

        /// <summary>pims 旧契约：仅传用户 Id（快照版本由 ReviewedUsers 以当前版本补齐）。</summary>
        public List<string> UserIds
        {
            get => Targets.Select(x => x.Id).ToList();
            set => Targets = value.Select(id => new RevisionTarget(id, "")).ToList();
        }
    }
}

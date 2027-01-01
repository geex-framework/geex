using System.Collections.Generic;
using System.Linq;
using Geex.Extensions.Identity.Requests;
using Geex.MultiTenant;
using MongoDB.Entities;

namespace Geex.Extensions.Identity
{
    public interface IOrg : ITenantFilteredEntity, IRevisioned
    {
        new string Revision { get; }

        /// <summary>
        ///     所有父组织编码
        /// </summary>
        List<string> AllParentOrgCodes { get; }

        /// <summary>
        ///     所有父组织
        /// </summary>
        //IQueryable<IOrg> AllParentOrgs { get; }

        /// <summary>
        ///     所有子组织编码
        /// </summary>
        List<string> AllSubOrgCodes { get; }

        /// <summary>
        ///     所有子组织
        /// </summary>
        //IQueryable<Org> AllSubOrgs { get; }

        /// <summary>
        ///     直系子组织编码
        /// </summary>
        List<string> DirectSubOrgCodes { get; }

        /// <summary>
        ///     直系子组织
        /// </summary>
        //IQueryable<Org> DirectSubOrgs { get; }

        /// <summary>
        ///     父组织
        /// </summary>
        //Org ParentOrg { get; }

        /// <summary>
        ///     父组织编码
        /// </summary>
        string ParentOrgCode { get; }

        /// <summary>
        ///     以.作为分割线的编码
        /// </summary>
        string Code { get; }

        string Name { get; set; }

        /// <summary>
        ///   组织类型  
        /// </summary>
        OrgTypeEnum OrgType { get; set; }

        /// <summary>
        ///     是否已归档。口径：业务侧约定的"封存"标记（如学校场景毕业届的组织节点），
        ///     框架不改变任何默认查询行为——是否排除归档节点由调用方在查询时显式过滤；
        ///     归档节点的历史数据（单据快照、归属引用）保持原样可查。
        /// </summary>
        bool IsArchived { get; set; }

        /// <summary>
        ///     所有父组织
        /// </summary>
        IQueryable<IOrg> AllParentOrgs { get; }

        /// <summary>
        ///     所有子组织
        /// </summary>
        IQueryable<IOrg> AllSubOrgs { get; }

        /// <summary>
        ///     直系子组织
        /// </summary>
        IEnumerable<IOrg> DirectSubOrgs { get; }

        /// <summary>
        ///     父组织
        /// </summary>
        IOrg ParentOrg { get; }

        /// <summary>
        ///     使用当前工作单元跟踪的组织修改子树编码. 返回时, 本工作单元内的成员和业务引用已同步, 由外层统一保存.
        ///     若引用迁移失败, 则当前事务回滚, 调用方须使用新工作单元重试.
        /// </summary>
        /// <param name="newOrgCode">目标完整组织编码.</param>
        void SetCode(string newOrgCode);

        /// <summary>
        ///     更新组织信息
        /// </summary>
        void UpdateOrg(UpdateOrgRequest request);

        /// <summary>
        ///     移动组织到新的父级. 成员和业务引用按 <see cref="SetCode"/> 同步.
        /// </summary>
        /// <param name="request">原组织 ID/版本和选择的父组织. 显式 null 表示移到根级.</param>
        void MoveToParent(MoveOrgRequest request);
    }
}

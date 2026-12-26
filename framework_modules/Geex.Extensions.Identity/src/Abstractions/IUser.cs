using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.BlobStorage;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.Storage;

namespace Geex.Extensions.Identity
{
    public interface IUser : IAuthUser, IEntity
    {
        new string Revision { get; }
        IReadOnlyList<string> RoleIds { get; }
        IReadOnlyList<string> OrgCodes { get; }
        string? DeactivationDate { get; }
        public List<string> Permissions { get; }
        List<UserClaim> Claims { get; set; }
        IQueryable<UserLogin> Logins { get; }
        IQueryable<IOrg> Orgs { get; }
        Lazy<IBlobObject?> AvatarFile { get; }
        string? AvatarFileId { get; set; }
        IQueryable<IRole> Roles { get; }
        List<string> RoleNames { get; }
        void AssignRoles(params IEnumerable<string> roles);
        void AssignOrgs(params IEnumerable<string> orgs);
        Task EditAsync(EditUserRequest request, CancellationToken cancellationToken = default);
        UserLogin UpsertLogin(
            LoginProviderEnum provider,
            string loginProviderId,
            IEnumerable<Claim>? providerClaims = null);
        new IUser SetPassword(string? password);
        // 显式实现父接口方法，委托给子接口的实现
        IAuthUser IAuthUser.SetPassword(string? password)
        {
            return SetPassword(password); // 调用子接口的实现
        }
    }
}

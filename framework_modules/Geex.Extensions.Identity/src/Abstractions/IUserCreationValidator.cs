using System;
using System.Linq;
using System.Text.RegularExpressions;
using Geex.Extensions.Identity.Core.Entities;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Entities;

namespace Geex.Extensions.Identity
{
    public interface IUserCreationValidator
    {
        public DbContext DbContext { get; }
        internal const string UsernameUsedByPhone = "用户名不能与其他用户的手机号相同.";

        internal static void CheckUsername(IQueryable<User> users, string username)
        {
            if (string.IsNullOrWhiteSpace(username) || !Regex.IsMatch(username, @"\A[\w\d_@\.]+\z"))
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "用户名必填, 仅支持文字/数字/下划线/@/点.");
            if (users.Any(o => o.Username == username))
                throw new WriteConflictException(WriteConflictReason.DuplicateValue, "用户名已存在, 如有疑问, 请联系管理员.", "username");
        }

        public void Check(User user)
        {
            var tenant = DbContext.ServiceProvider.GetService<ICurrentTenant>()?.Code;
            var users = DbContext.Query<User>().InTenant(tenant);
            CheckUsername(users, user.Username);
            if (users.Any(o => o.PhoneNumber == user.Username))
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: UsernameUsedByPhone);
            User.CheckContacts(users, user.Email, user.PhoneNumber);
        }
    }
}

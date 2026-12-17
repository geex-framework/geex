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
                throw new BusinessException(GeexExceptionType.Conflict, message: "用户名已存在, 如有疑问, 请联系管理员.");
        }

        public void Check(User user)
        {
            var emailEmpty = user.Email.IsNullOrEmpty();
            var phoneEmpty = user.PhoneNumber.IsNullOrEmpty();
            if (!phoneEmpty && !user.PhoneNumber.IsValidPhoneNumber())
            {
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "手机号格式无效.");
            }

            if (!emailEmpty && !user.Email.IsValidEmail())
            {
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "邮箱格式无效.");
            }

            var tenant = DbContext.ServiceProvider.GetService<ICurrentTenant>()?.Code;
            var users = DbContext.Query<User>().InTenant(tenant);
            CheckUsername(users, user.Username);
            if (users.Any(o => o.PhoneNumber == user.Username))
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: UsernameUsedByPhone);
            if (!emailEmpty && users.Any(o => o.Email == user.Email))
                throw new BusinessException(GeexExceptionType.Conflict, message: "注册的邮箱已存在, 如有疑问, 请联系管理员.");
            if (!phoneEmpty && users.Any(o => o.PhoneNumber == user.PhoneNumber))
                throw new BusinessException(GeexExceptionType.Conflict, message: "注册的手机号已存在, 如有疑问, 请联系管理员.");
        }
    }
}

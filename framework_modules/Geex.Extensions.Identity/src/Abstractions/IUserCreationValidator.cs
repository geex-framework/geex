using System;
using System.Linq;
using System.Text.RegularExpressions;
using Geex.Extensions.Identity.Core.Entities;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Entities;

namespace Geex.Extensions.Identity
{
    public interface IUserCreationValidator
    {
        public DbContext DbContext { get; }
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

            //数字\字母\下划线\@符号\.符号
            if (string.IsNullOrWhiteSpace(user.Username) || !Regex.IsMatch(user.Username, @"\A[\w\d_@\.]+\z"))
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "用户名必填, 仅支持文字/数字/下划线/@/点.");
            if (!user.Username.IsNullOrEmpty())
            {
                var emailConflict = DbContext.Query<User>().Any(o => o.Username == user.Username);
                if (emailConflict)
                {
                    throw new BusinessException(GeexExceptionType.Conflict, message: "用户名已存在, 如有疑问, 请联系管理员.");
                }
            }
            if (!emailEmpty)
            {
                var emailConflict = DbContext.Query<User>().Any(o => o.Email == user.Email);
                if (emailConflict)
                {
                    throw new BusinessException(GeexExceptionType.Conflict, message: "注册的邮箱已存在, 如有疑问, 请联系管理员.");
                }
            }
            if (!phoneEmpty)
            {
                var phoneConflict = DbContext.Query<User>().Any(o => o.PhoneNumber == user.PhoneNumber);
                if (phoneConflict)
                {
                    throw new BusinessException(GeexExceptionType.Conflict, message: "注册的手机号已存在, 如有疑问, 请联系管理员.");
                }
            }
        }
    }
}

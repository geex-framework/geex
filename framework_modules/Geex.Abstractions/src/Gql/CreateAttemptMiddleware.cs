using System;
using System.Security.Claims;
using System.Threading.Tasks;
using HotChocolate;
using HotChocolate.Language;
using HotChocolate.Resolvers;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using StackExchange.Redis;
using StackExchange.Redis.Extensions.Core.Abstractions;

namespace Geex.Gql;

internal sealed class CreateAttemptMiddleware(FieldDelegate next, IHttpContextAccessor accessor,
    GeexCoreModuleOptions options, IHostEnvironment environment)
{
    internal const string Unconfirmed = "CreateResultUnconfirmed";

    private readonly string _prefix = options.RedisKeyPrefix(environment.EnvironmentName) + "create:";

    public ValueTask InvokeAsync(IMiddlewareContext context)
    {
        if (context.Operation.Type == OperationType.Mutation &&
            context.ObjectType == context.Operation.RootType &&
            context.Operation.RootSelectionSet.Selections.Count == 1 &&
            context.Selection.Field.Name.StartsWith("create", StringComparison.Ordinal) &&
            accessor.HttpContext is { } http &&
            http.Request.Headers.TryGetValue("X-Geex-Create-Attempt", out var attempt))
        {
            return DeliverAsync(context, http.User, attempt.ToString());
        }

        return next(context);
    }

    private async ValueTask DeliverAsync(IMiddlewareContext context, ClaimsPrincipal actor, string attempt)
    {
        if (Guid.TryParseExact(attempt, "N", out var id))
        {
            var tenant = Uri.EscapeDataString(actor.FindFirst(GeexClaimType._Tenant)?.Value ?? "");
            var user = Uri.EscapeDataString(actor.FindUserId() ?? "");
            var key = $"{_prefix}{tenant}:{user}:{id:N}";
            var database = context.Services.GetRequiredService<IRedisDatabase>().Database;
            // 连接可能在提交后丢失. 标记覆盖原请求和重发各自的 10 分钟执行窗口.
            if (await database.StringSetAsync(key, "1", TimeSpan.FromMinutes(20), When.NotExists))
            {
                await next(context);
                return;
            }
        }

        context.ReportError(ErrorBuilder.New()
            .SetCode(Unconfirmed)
            .SetMessage("无法确认新增结果, 请先核实原操作.")
            .SetPath(context.Path)
            .Build());
        context.Result = null;
    }
}

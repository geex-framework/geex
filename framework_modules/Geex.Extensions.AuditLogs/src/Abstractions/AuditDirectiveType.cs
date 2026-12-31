using System;
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Collections.Generic;
using System.Linq;
using Geex.Extensions.AuditLogs.Core.Entities;
using Geex.Extensions.AuditLogs.Utils;
using Geex.Extensions.Authentication;
using Geex.Extensions.Authentication.Core.Entities;
using Geex.Storage;
using HotChocolate;
using HotChocolate.Types;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using MongoDB.Entities;

using DirectiveLocation = HotChocolate.Types.DirectiveLocation;


namespace Geex.Extensions.AuditLogs
{
    public class AuditDirectiveType
    {
        public const string DirectiveName = "audit";
        public class Config : GqlConfig.Directive<AuditDirectiveType>
        {
            /// <inheritdoc />
            protected override void Configure(IDirectiveTypeDescriptor<AuditDirectiveType> descriptor)
            {
                descriptor.Name(DirectiveName);
                descriptor.Location(DirectiveLocation.FieldDefinition);
                descriptor.Use((next, directive) => async context =>
                {
                    var user = context.Service<ICurrentUser>();
                    var traceId = Activity.Current?.TraceId.ToString();
                    var operationType = context.Operation.Type;
                    var operationName = context.Operation.Name;
                    var clientIp = context.Service<IHttpContextAccessor>()?.HttpContext?.Connection.RemoteIpAddress?.ToString();
                    var reportedErrors = new List<IError>();
                    var hadErrorState = context.LocalContextData.TryGetValue(AuditErrorListener.ContextKey, out var previousErrors);
                    context.LocalContextData = context.LocalContextData.SetItem(AuditErrorListener.ContextKey, reportedErrors);
                    Exception? failure = null;
                    try
                    {
                        await next.Invoke(context);
                    }
                    catch (Exception error)
                    {
                        failure = error;
                        context.ReportError(error);
                    }
                    finally
                    {
                        context.LocalContextData = hadErrorState
                            ? context.LocalContextData.SetItem(AuditErrorListener.ContextKey, previousErrors)
                            : context.LocalContextData.Remove(AuditErrorListener.ContextKey);
                    }

                    try
                    {
                        var data = new GraphQlLogData(context.Operation.Document, context.Operation.Definition, context.Operation.RootType);
                        using var uow = new GeexDbContext(context.RequestServices);
                        var session = context.Result switch
                        {
                            ResolveLoginResult resolved => resolved.Session,
                            UserSession signedIn when signedIn.LoginProvider != LoginProviderEnum.PersonalAccessToken => signedIn,
                            _ => null
                        };
                        var logEntry = new AuditLog
                        {
                            TraceId = traceId,
                            OperationType = operationType,
                            OperationName = operationName,
                            OperatorId = user.UserId,
                            LoginProvider = session?.LoginProvider,
                            Operation = data.Query,
                            Variables = JsonNode.Parse(data.ProtectJson(context.Variables.ToJson())),
                            ClientIp = clientIp,
                            Result = JsonNode.Parse(data.ProtectJson(failure != null
                                ? failure.ToExceptionModel().ToJson()
                                : reportedErrors.Count > 0
                                    ? reportedErrors.Select(error => new
                                    {
                                        error.Message,
                                        error.Code,
                                        Path = error.Path?.ToString(),
                                        error.Extensions,
                                    }).ToJson()
                                    : context.Result.ToJson())),
                            IsSuccess = failure == null && !context.HasErrors,
                        };
                        uow.Attach(logEntry);
                        await uow.SaveChanges();
                        // 字段审计独立保留, 登录归属只在外层会话事务提交后生效.
                        if (logEntry.IsSuccess && session?.UserId is { } loginUserId)
                        {
                            var id = logEntry.Id;
                            context.Service<IUnitOfWork>().DbContext.AfterCommit((typeof(AuditLog), id), () =>
                                DB.Collection<AuditLog>().UpdateOneAsync(x => x.Id == id,
                                    Builders<AuditLog>.Update.Set(x => x.LoginUserId, loginUserId)));
                        }
                    }
                    catch (Exception error)
                    {
                        context.Service<ILogger<AuditDirectiveType>>().LogError(error, "AuditLog failed for {OperationName} on trace {TraceId}.", operationName, traceId);
                    }
                });

                base.Configure(descriptor);
            }
        }
    }
}

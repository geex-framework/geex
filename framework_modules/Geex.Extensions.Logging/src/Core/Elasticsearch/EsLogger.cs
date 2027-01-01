using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.Json;
using Geex.Extensions.Logging.Commom;
using Microsoft.Extensions.Logging;

namespace Geex.Extensions.Logging.Elasticsearch
{
    public class EsLogger : ILogger
    {
        private readonly BatchingLoggerProvider _provider;
        private readonly string _category;
        private readonly string _serviceName;
        private readonly string _serverIp;
        private readonly string _env;
        private static readonly JsonSerializerOptions SerializerSettings = new(JsonExtension.DefaultSerializeSettings)
        {
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false
        };

        public EsLogger(BatchingLoggerProvider loggerProvider, string categoryName, string env, string serviceName,
            string serverIp)
        {
            _provider = loggerProvider;
            _category = categoryName;
            _serviceName = serviceName;
            _serverIp = serverIp;
            _env = env;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return logLevel != LogLevel.None && _provider.IsEnabled;
        }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatterOrDefaultMessage)
        {
            if (!IsEnabled(logLevel)) return;
            Log(DateTimeOffset.Now, logLevel, eventId, state as object[], exception,
                formatterOrDefaultMessage(state, exception));
        }

        public void Log(DateTimeOffset timestamp, LogLevel logLevel, EventId eventId, object[]? state,
            Exception? exception, string formatterOrDefaultMessage)
        {
            var jsonData = new Dictionary<string, object>()
            {
                {"timestamp", timestamp},
                {"level", logLevel.ToString()},
                {"env", _env},
                {"serviceName", _serviceName},
                {"serverIp", _serverIp},
                {"category", _category},
                {"eventId", eventId},
                {"message", formatterOrDefaultMessage},
            };
            if (Activity.Current is { } activity) jsonData["traceId"] = activity.TraceId.ToString();
            if (exception != null)
            {
                var exceptions = new List<ExceptionModel>();
                WriteException(exceptions, exception, 0);
                jsonData["exceptions"] = exceptions;
            }

            if (state != default)
            {
                jsonData["data"] = state;
            }

            _provider.AddMessage(timestamp, LogRedaction.Json(JsonSerializer.Serialize(jsonData, SerializerSettings)));
        }

        private void WriteException(List<ExceptionModel> exceptionList, Exception exception, int depth)
        {
            WriteSingleException(exceptionList, exception, depth);
            if (exception.InnerException != null && depth < 20)
                WriteException(exceptionList, exception.InnerException, ++depth);
        }

        private void WriteSingleException(List<ExceptionModel> exceptionList, Exception exception, int depth)
        {
            exceptionList.Add(new ExceptionModel
            {
                depth = depth,
                message = exception.Message,
                source = exception.Source,
                stackTrace = exception.StackTrace,
                hResult = exception.HResult,
            });
        }

        internal class ExceptionModel
        {
            public int depth { get; set; }
            public string message { get; set; } = string.Empty;
            public string? source { get; set; }
            public string? stackTrace { get; set; }
            public int hResult { get; set; }
        }
    }
}

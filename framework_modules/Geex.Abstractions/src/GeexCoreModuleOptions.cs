using System;
using mediatx.rabbitmq;
using MongoDB.Driver;
using StackExchange.Redis.Extensions.Core.Configuration;

namespace Geex
{
    public class GeexCoreModuleOptions : GeexModuleOptions
    {
        public string ConnectionString { get; set; } = "mongodb://localhost:27017/x_proj_x";
        /// <summary>
        /// 后端host基地址
        /// </summary>
        public string Host { get; set; } = "https://x_proj_x.api.dev.geexorggeex.com";
        public string AppName { get; set; } = "x_proj_x";
        public RedisConfiguration? Redis { get; set; }

        internal string RedisKeyPrefix(string environment) =>
            "geex:" + string.Join(":", Array.ConvertAll(new[] { AppName, environment,
                new MongoUrl(ConnectionString).DatabaseName, Redis?.Database.ToString() ?? "" },
                value => Uri.EscapeDataString(value ?? ""))) + ":";

        /// <summary>
        /// 是否在response中抛出异常信息
        /// </summary>
        public bool IncludeExceptionDetails { get; set; } = true;
        /// <summary>
        /// 是否使用migration自动初始化数据
        /// </summary>
        public bool? AutoMigration { get; set; }
        /// <summary>
        /// 分页获取数据最多数量
        /// </summary>
        public int? MaxPageSize { get; set; } = 1000;

        internal const int DefaultMaxPostFilterCandidates = 1000;

        /// <summary>执行显式 PostFilter 前允许的最大候选记录数, 与分页大小无关.</summary>
        public int MaxPostFilterCandidates { get; set; } = DefaultMaxPostFilterCandidates;

        /// <summary>
        /// 启用数据库命令语句日志, !极度影响性能
        /// </summary>
        public bool EnableDataLogging { get; set; } = false;
        /// <summary>
        /// 开启后端元数据功能
        /// </summary>
        public bool DisableIntrospection { get; set; } = false;

        public bool AutoBatchLoad { get; set; } = true;

        public string CorsRegex { get; set; } = ".+";
        public RabbitMqConfiguration? RabbitMq { get; set; }
    }
}

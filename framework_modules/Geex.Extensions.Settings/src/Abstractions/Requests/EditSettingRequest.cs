using System.Text.Json.Nodes;
using HotChocolate;
using MediatX;

namespace Geex.Extensions.Settings.Requests
{
    public record EditSettingRequest : IRequest<ISetting>
    {
        public required SettingDefinition Name { get; set; }
        /// <summary>可选：调用方持有的设置快照版本。pims 旧调用不传时不做快照断言（提交期仍有乐观锁）。</summary>
        public string? Revision { get; set; }
        public Optional<JsonNode?> Value { get; set; }
        public string? ScopedKey { get; set; }
        public required SettingScopeEnumeration Scope { get; set; }
    }
}

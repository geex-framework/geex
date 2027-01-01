using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ElasticSearch;
using Elasticsearch.Net;
using Geex.Extensions.Logging.Commom;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Geex.Extensions.Logging.Elasticsearch;

[ProviderAlias("Elasticsearch")]
public class EsLoggerProvider : BatchingLoggerProvider
{
    private readonly IHostEnvironment _env;
    private static readonly string ServerIp = Dns.GetHostAddresses(Dns.GetHostName()).GetLocalIPv4()?.ToString() ?? string.Empty;
    private readonly ElasticsearchHelper _esHelper;

    public EsLoggerProvider(IOptionsMonitor<EsLoggerOptions> options, IHostEnvironment env) : base(options)
    {
        _env = env;
        _esHelper = ElasticsearchHelper.Create(options.CurrentValue);
    }

    public EsLoggerProvider(EsLoggerOptions options, IHostEnvironment env) : base(options)
    {
        _env = env;
        _esHelper = ElasticsearchHelper.Create(options);
    }

    public override ILogger CreateLogger(string categoryName) =>
        new EsLogger(this, categoryName, _env.EnvironmentName, _env.ApplicationName, ServerIp);

    protected override async Task WriteMessagesAsync(IEnumerable<LogMessage> messages, CancellationToken token)
    {
        var batch = messages as IReadOnlyList<LogMessage> ?? messages.ToList();
        try { await _esHelper.RegisterTemplateIfNeededAsync(token); }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            // The helper selects the dead-letter index until registration succeeds.
            RecordError("template", error);
        }

        var response = await PostToEsAsync<BytesResponse>(batch, token);
        if (!response.Success)
            throw response.OriginalException ?? new InvalidOperationException("Elasticsearch bulk request failed.");

        using var json = JsonDocument.Parse(response.Body);
        var items = json.RootElement.GetProperty("items");
        if (items.GetArrayLength() != batch.Count)
            throw new JsonException("Elasticsearch bulk response does not match the submitted batch.");

        var rejected = new List<LogMessage>();
        for (int index = 0; index < batch.Count; index++)
        {
            var item = items[index].GetProperty("index");
            if (!item.TryGetProperty("status", out var status) || !status.TryGetInt32(out var code) ||
                code is < 200 or >= 300 || item.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
                rejected.Add(batch[index]);
        }
        if (rejected.Count > 0)
            RecordWriteResult(batch.Count, rejected, "elasticsearch_item", new InvalidOperationException("Elasticsearch rejected log items."));
    }

    protected virtual Task<T> PostToEsAsync<T>(IEnumerable<LogMessage> messages, CancellationToken token)
        where T : class, IElasticsearchResponse, new()
    {
        var payload = new List<string>();
        foreach (var message in messages)
        {
            var indexName = _esHelper.GetIndexForEvent(message, message.Timestamp.ToUniversalTime());
            var pipeline = _esHelper.Options.PipelineNameDecider?.Invoke(message) ?? _esHelper.Options.PipelineName;
            object action = string.IsNullOrWhiteSpace(pipeline)
                ? new { index = new { _index = indexName } }
                : new { index = new { _index = indexName, pipeline } };
            payload.Add(_esHelper.Serialize(action));
            payload.Add(message.Message);
        }
        return _esHelper.Client.BulkAsync<T>(PostData.MultiJson(payload), null, token);
    }
}

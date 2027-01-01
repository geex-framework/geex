using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Elasticsearch.Net;
using Geex.Extensions.Logging.Commom;

namespace Geex.Extensions.Logging.Elasticsearch
{
    internal class ElasticsearchHelper
    {
        private static readonly Regex _indexFormatRegex = new Regex(@"^(.*)(?:\{0\:.+\})(.*)$");
        private readonly EsLoggerOptions _options;
        private readonly Func<LogMessage, string> _indexDecider;
        private readonly string _templateName;
        private readonly string _templateMatchString;

        private readonly ElasticLowLevelClient _client;

        public static ElasticsearchHelper Create(EsLoggerOptions options)
        {
            if (options == null)
                throw new ArgumentNullException(nameof(options));
            return new ElasticsearchHelper(options);
        }

        private ElasticsearchHelper(EsLoggerOptions options)
        {
            if (string.IsNullOrWhiteSpace(options.IndexFormat)) throw new ArgumentException("options.IndexFormat");
            if (string.IsNullOrWhiteSpace(options.TypeName)) throw new ArgumentException("options.TypeName");
            if (string.IsNullOrWhiteSpace(options.TemplateName)) throw new ArgumentException("options.TemplateName");

            _options = options;
            _templateName = options.TemplateName;
            _templateMatchString = _indexFormatRegex.Replace(options.IndexFormat, @"$1*$2");
            _indexDecider = options.IndexDecider ?? (logMsg => string.Format(options.IndexFormat, logMsg.Timestamp));

            if (!string.IsNullOrEmpty(options.ElasticsearchUrl))
            {
                options.ConnectionPool = new SingleNodeConnectionPool(new Uri(options.ElasticsearchUrl));
            }

            var configuration = new ConnectionConfiguration(options.ConnectionPool, options.Connection, options.Serializer)
                .RequestTimeout(options.ConnectionTimeout);
            if (!options.Username.IsNullOrEmpty())
            {
                configuration.BasicAuthentication(options.Username, options.Password);
            }
            if (options.ModifyConnectionSettings != null)
                configuration = options.ModifyConnectionSettings(configuration);

            _client = new ElasticLowLevelClient(configuration);
            TemplateRegistrationSuccess = !options.AutoRegisterTemplate;
        }

        public EsLoggerOptions Options => _options;
        public IElasticLowLevelClient Client => _client;

        public bool TemplateRegistrationSuccess { get; private set; }

        public string Serialize(object o)
        {
            return _client.Serializer.SerializeToString(o, SerializationFormatting.None);
        }

        public string GetIndexForEvent(LogMessage e, DateTimeOffset offset)
        {
            if (!TemplateRegistrationSuccess) return string.Format(_options.DeadLetterIndexName, offset);
            return _indexDecider(e);
        }

        public async Task RegisterTemplateIfNeededAsync(CancellationToken token)
        {
            if (TemplateRegistrationSuccess) return;

            if (!_options.OverwriteTemplate)
            {
                var exists = await _client.Indices.TemplateExistsForAllAsync<BytesResponse>(_templateName, null, token);
                if (exists.HttpStatusCode == 200)
                {
                    TemplateRegistrationSuccess = true;
                    return;
                }
                if (exists.HttpStatusCode != 404)
                    throw exists.OriginalException ?? new InvalidOperationException("Elasticsearch template lookup failed.");
            }

            var template = GetTemplateData();
            PostData body = template is string text ? PostData.String(text) : PostData.Serializable(template);
            var result = await _client.Indices.PutTemplateForAllAsync<BytesResponse>(_templateName, body, null, token);
            if (!result.Success)
                throw result.OriginalException ?? new InvalidOperationException("Elasticsearch template registration failed.");
            TemplateRegistrationSuccess = true;
        }

        private object GetTemplateData()
        {
            if (_options.GetTemplateContent != null)
                return _options.GetTemplateContent();

            var settings = new Dictionary<string, string>
            {
                {"index.refresh_interval", "5s"}
            };

            if (_options.NumberOfShards.HasValue)
                settings.Add("number_of_shards", _options.NumberOfShards.Value.ToString());

            if (_options.NumberOfReplicas.HasValue)
                settings.Add("number_of_replicas", _options.NumberOfReplicas.Value.ToString());

            return ElasticsearchTemplateProvider.GetTemplate(settings, _templateMatchString);
        }
    }
}

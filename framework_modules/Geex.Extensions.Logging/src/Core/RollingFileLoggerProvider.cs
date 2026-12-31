// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in https://github.com/aspnet/Logging for license information.
// https://github.com/aspnet/Logging/blob/2d2f31968229eddb57b6ba3d34696ef366a6c71b/src/Microsoft.Extensions.Logging.AzureAppServices/Internal/FileLoggerProvider.cs

using System;
using System.Collections.Generic;
using System.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Logging.Commom;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Geex.Extensions.Logging
{
    /// <summary>
    /// An <see cref="ILoggerProvider" /> that writes logs to a file
    /// </summary>
    [ProviderAlias("RollingFile")]
    public class RollingFileLoggerProvider : BatchingLoggerProvider
    {
        private readonly string _path;
        private readonly string _fileName;
        private readonly string _extension;
        private readonly int? _maxFileSize;
        private readonly int? _maxRetainedFiles;
        private readonly string _dateFormat;

        /// <summary>
        /// Creates an instance of the <see cref="RollingFileLoggerProvider" /> 
        /// </summary>
        /// <param name="options">The options object controlling the logger</param>
        public RollingFileLoggerProvider(IOptionsMonitor<RollingFileLoggerOptions> options) : base(options)
        {
            var loggerOptions = options.CurrentValue;
            _path = loggerOptions.LogDirectory;
            _fileName = loggerOptions.FileName;
            _extension = "." + loggerOptions.Extension;
            _maxFileSize = loggerOptions.FileSizeLimit;
            _maxRetainedFiles = loggerOptions.RetainedFileCountLimit;
            _dateFormat = loggerOptions.Periodicity switch
            {
                PeriodicityOptions.Minutely => "yyyyMMddHHmm",
                PeriodicityOptions.Hourly => "yyyyMMddHH",
                PeriodicityOptions.Daily => "yyyyMMdd",
                PeriodicityOptions.Monthly => "yyyyMM",
                _ => throw new InvalidDataException("Invalid periodicity"),
            };
        }

        /// <inheritdoc />
        protected override async Task WriteMessagesAsync(IEnumerable<LogMessage> messages, CancellationToken cancellationToken)
        {
            Directory.CreateDirectory(_path);

            foreach (var group in messages.GroupBy(item => GetFullName(item.Timestamp)))
            {
                var pending = group.ToList();
                try
                {
                    using var writer = File.AppendText(group.Key);
                    if (_maxFileSize is { } limit)
                    {
                        long remaining = limit - writer.BaseStream.Length;
                        var rejected = new List<LogMessage>();
                        pending.RemoveAll(item =>
                        {
                            var bytes = Encoding.UTF8.GetByteCount(item.Message);
                            if (bytes > remaining)
                            {
                                rejected.Add(item);
                                return true;
                            }
                            remaining -= bytes;
                            return false;
                        });
                        if (rejected.Count > 0) RecordWriteFailure(rejected, "file_size");
                    }
                    foreach (var item in pending)
                        await writer.WriteAsync(item.Message.AsMemory(), cancellationToken).ConfigureAwait(false);
                }
                catch (Exception error) when (!cancellationToken.IsCancellationRequested)
                {
                    RecordWriteFailure(pending, "file", error);
                }
            }

            try { RollFiles(); }
            catch (Exception error) { RecordError("retention", error); }
        }

        private string GetFullName(DateTimeOffset timestamp)
            => Path.Combine(_path, _fileName + timestamp.ToString(_dateFormat, CultureInfo.InvariantCulture) + _extension);

        private bool IsRollingFile(FileInfo file)
        {
            var name = file.Name;
            return name.Length == _fileName.Length + _dateFormat.Length + _extension.Length
                && name.StartsWith(_fileName, StringComparison.Ordinal)
                && name.EndsWith(_extension, StringComparison.Ordinal)
                && DateTime.TryParseExact(name.AsSpan(_fileName.Length, _dateFormat.Length), _dateFormat,
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
        }

        /// <summary>
        /// Deletes old log files, keeping a number of files defined by <see cref="RollingFileLoggerOptions.RetainedFileCountLimit" />
        /// </summary>
        protected void RollFiles()
        {
            if (_maxRetainedFiles > 0)
            {
                var files = new DirectoryInfo(_path)
                    .EnumerateFiles()
                    .Where(IsRollingFile)
                    .OrderByDescending(f => f.Name, StringComparer.Ordinal)
                    .Skip(_maxRetainedFiles.Value);

                foreach (var item in files)
                {
                    item.Delete();
                }
            }
        }
    }
}

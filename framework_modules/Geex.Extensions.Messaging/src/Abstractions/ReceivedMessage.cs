using System;
using System.Text.Json.Nodes;
using System.Collections.Generic;
using System.Linq;
using Geex.Extensions.Messaging.Core.Entities;

namespace Geex.Extensions.Messaging;

public sealed record MessageInbox(IQueryable<Message> Messages, IReadOnlyDictionary<string, MessageReceipt> Receipts);

public sealed record MessageReceipt(string Id, string Generation);

public sealed record ReceivedMessage(string Id, string Title, MessageType MessageType, MessageSeverityType Severity,
    DateTimeOffset CreatedOn, JsonNode? Meta, IMessageContent? Content, string? FromUserId, MessageReceipt Receipt, string Revision);

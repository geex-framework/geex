using System;
using System.Collections.Generic;
using Geex.MultiTenant;
using Geex.Storage;

namespace Geex.Extensions.Identity.Core.Entities;

public sealed class UserChangeValue
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public List<string> Before { get; set; } = new();
    public List<string> After { get; set; } = new();
}

public sealed partial class UserChangeRecord : Entity<UserChangeRecord>, ITenantFilteredEntity
{
    public string UserId { get; set; } = "";
    public string? TenantCode { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public string? ActorId { get; set; }
    public string ActorName { get; set; } = "";
    public string Source { get; set; } = "";
    public List<UserChangeValue> Changes { get; set; } = new();
}

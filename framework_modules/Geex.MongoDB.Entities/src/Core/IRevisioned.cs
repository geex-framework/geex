using System;
using MongoDB.Driver;
using MongoDB.Entities.Interceptors;

namespace MongoDB.Entities;

/// <summary>Opts a tracked entity into document-level optimistic concurrency. Map its CLR Revision property to a BSON string.</summary>
public interface IRevisioned : IEntityBase
{
    string Revision { get; set; }
}

/// <summary>Match a reviewed document in a conditional write using the same version semantics as tracked saves.</summary>
public static class RevisionFilter
{
    public static FilterDefinition<T> For<T>(string? expected) where T : IRevisioned
    {
        var field = DB.GetCacheInfo(typeof(T)).RevisionElementName
            ?? throw new InvalidOperationException($"{typeof(T)} must map Revision to a BSON string.");
        return RevisionSaveInterceptor.Match(field, expected);
    }
}

/// <summary>The local instance and its baseline before any uncommitted tracked writes.</summary>
public readonly record struct TrackedRevision<T>(T? Entity, string? OriginalRevision, bool HasUncommittedChanges)
    where T : class, IRevisioned;

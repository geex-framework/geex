namespace MongoDB.Entities;

/// <summary>Opts a tracked entity into document-level optimistic concurrency. Map its CLR Revision property to a BSON string.</summary>
public interface IRevisioned : IEntityBase
{
    string Revision { get; set; }
}

/// <summary>The local instance and its baseline before any uncommitted tracked writes.</summary>
public readonly record struct TrackedRevision<T>(T? Entity, string? OriginalRevision, bool HasUncommittedChanges)
    where T : class, IRevisioned;

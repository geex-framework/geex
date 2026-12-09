namespace MongoDB.Entities;

/// <summary>Opts a tracked entity into document-level optimistic concurrency on SaveChanges.</summary>
public interface IRevisioned : IEntityBase
{
    string Revision { get; set; }
}

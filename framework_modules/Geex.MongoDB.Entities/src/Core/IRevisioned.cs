namespace MongoDB.Entities;

/// <summary>Opts a tracked entity into document-level optimistic concurrency. Map its CLR Revision property to a BSON string.</summary>
public interface IRevisioned : IEntityBase
{
    string Revision { get; set; }
}

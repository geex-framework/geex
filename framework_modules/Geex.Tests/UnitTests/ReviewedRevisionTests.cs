using Geex.Extensions.Messaging;
using Geex.Extensions.Messaging.Core.Entities;

namespace Geex.Tests.UnitTests;

public class ReviewedRevisionTests
{
    [Fact]
    public void Only_an_explicit_first_version_matches_a_legacy_document()
    {
        var row = new Message("Legacy", MessageSeverityType.Info) { Revision = "" };
        row.RequireRevision("");
        Assert.Equal(WriteConflictReason.RevisionChanged,
            Assert.Throws<WriteConflictException>(() => row.RequireRevision(null!)).Reason);
        row.Revision = "next";
        Assert.Throws<WriteConflictException>(() => row.RequireRevision(""));
        row.RequireRevision("next");
    }

    [Fact]
    public void A_batch_checks_the_complete_distinct_set_and_each_reviewed_revision()
    {
        var a = new Message("A", MessageSeverityType.Info) { Id = "a", Revision = "1" };
        var b = new Message("B", MessageSeverityType.Info) { Id = "b", Revision = "2" };
        var rows = new[] { a, b };
        var first = new RevisionTarget("a", "1");
        var second = new RevisionTarget("b", "2");
        rows.RequireRevisions([second, first, first]);
        Assert.Equal(WriteConflictReason.SelectionChanged,
            Assert.Throws<WriteConflictException>(() => rows.RequireRevisions([first])).Reason);
        Assert.Throws<WriteConflictException>(() => rows.RequireRevisions([first, new("c", "2")]));
        Assert.Throws<WriteConflictException>(() => rows.RequireRevisions([first, second, new("a", "old")]));
        Assert.Equal(WriteConflictReason.RevisionChanged,
            Assert.Throws<WriteConflictException>(() => rows.RequireRevisions([first, new("b", "old")])).Reason);
    }
}

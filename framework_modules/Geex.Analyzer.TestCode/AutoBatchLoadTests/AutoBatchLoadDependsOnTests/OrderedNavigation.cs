using System.Linq;

using Geex.Storage;
using MongoDB.Entities;

namespace Geex.Analyzer.TestCode.AutoBatchLoadTests.AutoBatchLoadDependsOnTests
{
    public class OrderedLine : Entity<OrderedLine>
    {
        public int Position { get; set; }
    }

    public class OrderedDocument : Entity<OrderedDocument>
    {
        public OrderedDocument()
        {
            ConfigLazyQuery(x => x.Lines, _ => true, _ => _ => true);
        }

        public IQueryable<OrderedLine> Lines => LazyQuery(() => Lines).OrderBy(line => line.Position);

        public string LinesLabel => nameof(Lines);
        public string FirstPositionLabel => nameof(FirstLine.Position);

        public OrderedDocument Sibling { get; set; }
        public int SiblingCount => Sibling.Lines.Count();
        private int Count => Lines.Count();
        public bool HasLines => Count > 0;

        public OrderedLine FirstLine => Lines.FirstOrDefault();

        public IQueryable<OrderedLine> Visible => Lines.Where(line => line.Position > 0);
    }
}

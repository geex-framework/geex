using System.Linq;
using HotChocolate.Data.Filters;
using HotChocolate.Data.Sorting;
using HotChocolate.Types;
using MongoDB.Entities;

namespace Geex.Analyzer.TestCode.QueryTests;

public sealed class StockItem : EntityBase<StockItem>
{
    public int Stock { get; set; }
    public int Reserved { get; set; }
    public int Remaining => Stock - Reserved;
    public bool Ready => Remaining > 0;
    public bool CanDispatch => Ready && Allowed;
    public bool Allowed => CheckPermissions();
    private bool CheckPermissions() => Stock > 1;
}

public static class ComputedPropertyQueries
{
    public static void Configure(IUnitOfWork work, IFilterInputTypeDescriptor<StockItem> filters,
        ISortInputTypeDescriptor<StockItem> sorting)
    {
        var query = work.Query<StockItem>().Where(item => item.Ready);
        _ = query.Where(item => item.CanDispatch);
        _ = query.OrderBy(item => item.Remaining).ThenBy(item => item.Allowed);
        _ = query.ToList().AsQueryable().Where(item => item.CanDispatch);
        _ = query.AsEnumerable().OrderBy(item => item.Allowed);
        filters.Field(item => item.Ready);
        filters.Field(item => item.CanDispatch).Name("dispatchable");
        filters.PostFilterField(item => item.Allowed);
        sorting.Field(item => item.Remaining);
        sorting.Field(item => item.CanDispatch);
    }
}

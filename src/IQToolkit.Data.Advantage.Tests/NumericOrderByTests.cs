using System.Linq;
using Xunit;
using Xunit.Abstractions;

namespace IQToolkit.Data.Advantage.Tests
{
    /// <summary>
    /// A numeric column is sorted on (column + 0): ADS evaluates the whole SELECT list for every row before the TOP when
    /// the ORDER BY names a selected numeric column (LYON rental list on its amount: 5.5 s, 0.14 s with + 0).
    /// </summary>
    public class NumericOrderByTests
    {
        private readonly ITestOutputHelper _output;

        public NumericOrderByTests(ITestOutputHelper output)
        {
            _output = output;
            TestSetup.EnsureDatabase();
        }

        private static AdvantageQueryProvider GetProvider()
        {
            return AdvantageQueryProvider.Create($"Data Source={TestSetup.DataDir};ServerType={TestSetup.ServerType};TableType=CDX;ShowDeleted=False;");
        }

        private string Sql(AdvantageQueryProvider provider, IQueryable query)
        {
            var sql = provider.GetQueryText(query.Expression);
            _output.WriteLine(sql);
            return sql;
        }

        public class OrderRow
        {
            public int OrderId { get; set; }
            public string CustomerName { get; set; }
            public decimal Total { get; set; }
            public bool HasLines { get; set; }
        }

        // The grid's page: a projection with an association and an EXISTS, sorted on a numeric column, TOP n
        private static IQueryable<OrderRow> OrderRows(AdvantageQueryProvider provider)
        {
            var orders = provider.GetTable<Order>("Orders");
            return from o in orders
                   select new OrderRow
                   {
                       OrderId = o.OrderId,
                       CustomerName = o.Customer.Name,
                       Total = o.Total,
                       HasLines = orders.Any(other => other.CustomerId == o.CustomerId && other.OrderId != o.OrderId)
                   };
        }

        [Fact]
        public void GridPage_SortedOnDecimal_SortsOnExpression()
        {
            var provider = GetProvider();
            var query = OrderRows(provider).OrderByDescending(r => r.Total).ThenByDescending(r => r.OrderId).Take(2);

            Assert.Matches(@"ORDER BY \(t\d+\.\[Total\] \+ 0\) DESC, \(t\d+\.\[OrderId\] \+ 0\) DESC", Sql(provider, query));
            Assert.Equal(new[] { 102, 103 }, query.ToList().Select(r => r.OrderId).ToArray());
        }

        [Fact]
        public void NextPage_SortedOnDecimal_ReturnsTheRowsAfter()
        {
            var provider = GetProvider();
            var query = OrderRows(provider).OrderBy(r => r.Total).ThenBy(r => r.OrderId).Skip(1).Take(2);

            Assert.Contains("+ 0)", Sql(provider, query));
            Assert.Equal(new[] { 103, 102 }, query.ToList().Select(r => r.OrderId).ToArray());
        }

        [Fact]
        public void Double_IsSortedOnExpression()
        {
            var provider = GetProvider();
            var query = provider.GetTable<TestEntity>().OrderByDescending(t => t.Value).Select(t => t.Id);

            Assert.Matches(@"ORDER BY \(t\d+\.\[Value\] \+ 0\) DESC", Sql(provider, query));
            Assert.Equal(new[] { 4, 3, 2, 1 }, query.ToList().ToArray());
        }

        [Fact]
        public void CharAndDateColumns_AreSortedAsWritten()
        {
            var provider = GetProvider();
            var byName = provider.GetTable<Customer>("Customers").OrderByDescending(c => c.Name).Select(c => c.CustomerId);
            var byDate = provider.GetTable<Order>("Orders").OrderBy(o => o.OrderDate).Select(o => o.OrderId);

            Assert.DoesNotContain("+ 0", Sql(provider, byName));
            Assert.DoesNotContain("+ 0", Sql(provider, byDate));
            Assert.Equal(new[] { 3, 2, 1 }, byName.ToList().ToArray());
            Assert.Equal(new[] { 101, 103, 102 }, byDate.ToList().ToArray());
        }

        // The grid's filter popup and grouping: DISTINCT / GROUP BY keep the ORDER BY item as selected
        [Fact]
        public void FilterPopupValues_OnDecimal_RunAndAreSorted()
        {
            var provider = GetProvider();
            var distinct = OrderRows(provider).Select(r => r.Total).Distinct().OrderBy(t => t);
            var grouped = OrderRows(provider).GroupBy(r => r.Total).OrderBy(g => g.Key).Select(g => g.Key).Take(10);

            Sql(provider, distinct);
            Sql(provider, grouped);
            Assert.Equal(new[] { 100m, 150m, 200m }, distinct.ToList().ToArray());
            Assert.Equal(new[] { 100m, 150m, 200m }, grouped.ToList().ToArray());
        }
    }
}

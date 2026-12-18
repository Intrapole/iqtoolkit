using System.Linq;
using Advantage.Data.Provider;
using IQToolkit.Data.Mapping;
using Xunit;
using Xunit.Abstractions;

namespace IQToolkit.Data.Advantage.Tests
{
    /// <summary>
    /// One value of a related row read by a lookup, <c>(SELECT TOP 1 x FROM ...)</c>, instead of a join: one row per
    /// parent row whatever the related table returns. The rental list reads its client name this way: at a site
    /// without an ADS server the client join returned the same rental without end (index written in Windows order).
    /// </summary>
    public class FirstValueLookupTests
    {
        private readonly ITestOutputHelper _output;

        public FirstValueLookupTests(ITestOutputHelper output)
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
        }

        private static IQueryable<OrderRow> OrderRows(AdvantageQueryProvider provider)
        {
            var customers = provider.GetTable<Customer>("Customers");
            return from o in provider.GetTable<Order>("Orders")
                   select new OrderRow
                   {
                       OrderId = o.OrderId,
                       CustomerName = customers.Where(c => c.CustomerId == o.CustomerId).Select(c => c.Name).FirstOrDefault(),
                       Total = o.Total
                   };
        }

        private static void AssertLookup(string sql)
        {
            Assert.Matches(@"\(\s*SELECT TOP 1 ", sql);
            Assert.DoesNotContain("JOIN", sql);
            Assert.DoesNotContain("APPLY", sql);
        }

        [Fact]
        public void Lookup_IsAScalarSubquery_OneRowPerParent()
        {
            var provider = GetProvider();
            var query = OrderRows(provider).OrderBy(r => r.OrderId);

            AssertLookup(Sql(provider, query));
            var rows = query.ToList();
            Assert.Equal(new[] { 101, 102, 103 }, rows.Select(r => r.OrderId));
            Assert.Equal(new[] { "Alice", "Alice", "Bob" }, rows.Select(r => r.CustomerName.Trim()));
        }

        [Fact]
        public void Lookup_NoRelatedRow_GivesNull()
        {
            var provider = GetProvider();
            var customers = provider.GetTable<Customer>("Customers");
            var query = from o in provider.GetTable<Order>("Orders")
                        where o.OrderId == 101
                        select new OrderRow
                        {
                            OrderId = o.OrderId,
                            CustomerName = customers.Where(c => c.CustomerId == o.CustomerId + 1000).Select(c => c.Name).FirstOrDefault()
                        };

            var row = Assert.Single(query.ToList());
            Assert.Null(row.CustomerName);
        }

        // The grid's page: the lookup is computed for the page's rows, in the TOP select
        [Fact]
        public void Lookup_UnderATake_StaysInTheTopSelect()
        {
            var provider = GetProvider();
            var query = OrderRows(provider).OrderByDescending(r => r.OrderId).Take(2);

            var sql = Sql(provider, query);
            AssertLookup(sql);
            Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(sql, @"\bFROM \[Orders\]").Count);
            Assert.Equal(new[] { "Bob", "Alice" }, query.ToList().Select(r => r.CustomerName.Trim()));
        }

        [Fact]
        public void Lookup_SortedOn()
        {
            var provider = GetProvider();
            var query = OrderRows(provider).OrderByDescending(r => r.CustomerName).ThenBy(r => r.OrderId).Take(2);

            AssertLookup(Sql(provider, query));
            Assert.Equal(new[] { 103, 101 }, query.ToList().Select(r => r.OrderId));
        }

        [Fact]
        public void Lookup_FilteredOn()
        {
            var provider = GetProvider();
            var query = OrderRows(provider).Where(r => r.CustomerName.StartsWith("Al")).OrderBy(r => r.OrderId);

            AssertLookup(Sql(provider, query));
            Assert.Equal(new[] { 101, 102 }, query.ToList().Select(r => r.OrderId));
        }

        // The grid's find panel: capitals, accents folded by REPLACE, text anywhere in the value
        [Fact]
        public void Lookup_SearchedAsTheFindPanelDoes()
        {
            var provider = GetProvider();
            var query = OrderRows(provider)
                .Where(r => r.CustomerName.ToUpper().Replace("É", "E").Contains("LIC"))
                .OrderBy(r => r.OrderId);

            AssertLookup(Sql(provider, query));
            Assert.Equal(new[] { 101, 102 }, query.ToList().Select(r => r.OrderId));
        }

        // The grid's filter popup: the column's values with their counts
        [Fact]
        public void Lookup_GroupedOn()
        {
            var provider = GetProvider();
            var query = OrderRows(provider).GroupBy(r => r.CustomerName).Select(g => new { Name = g.Key, Count = g.Count() });

            AssertLookup(Sql(provider, query));
            var groups = query.ToList().Select(g => new { Name = g.Name.Trim(), g.Count }).OrderBy(g => g.Name).ToList();
            Assert.Equal(new[] { "Alice", "Bob" }, groups.Select(g => g.Name));
            Assert.Equal(new[] { 2, 1 }, groups.Select(g => g.Count));
        }

        [Fact]
        public void Lookup_DistinctValues()
        {
            var provider = GetProvider();
            var query = OrderRows(provider).Select(r => r.CustomerName).Distinct();

            AssertLookup(Sql(provider, query));
            Assert.Equal(new[] { "Alice", "Bob" }, query.ToList().Select(n => n.Trim()).OrderBy(n => n));
        }

        // Recognised by its name (AdvantageExecutor.Convert): the enum's value is the character stored
        private class CharBackedAttribute : System.Attribute { }

        [CharBacked]
        public enum Risk : ushort
        {
            Low = '1',
            High = '3'
        }

        [Table(Name = "RiskClients")]
        public class RiskClient
        {
            [Column(DbType = "Char(6)")]
            public string Code { get; set; }
            [Column(DbType = "Char(1)")]
            public Risk? Risk { get; set; }
        }

        [Table(Name = "RiskContacts")]
        public class RiskContact
        {
            [Column(DbType = "Char(10)")]
            public string Name { get; set; }
            [Column(DbType = "Char(6)")]
            public string ClientCode { get; set; }
        }

        private static void Execute(params string[] statements)
        {
            using (var connection = new AdsConnection($"Data Source={TestSetup.DataDir};ServerType={TestSetup.ServerType};TableType=CDX;ShowDeleted=False;Pooling=False;"))
            {
                connection.Open();
                using (var command = connection.CreateCommand())
                {
                    foreach (var sql in statements)
                    {
                        command.CommandText = sql;
                        command.ExecuteNonQuery();
                    }
                }
            }
        }
        // An enum read from a CHAR(1) column was not taken for one value: it became an OUTER APPLY, which ADS refuses
        [Fact]
        public void Lookup_OfAnEnum()
        {
            Execute(
                "CREATE TABLE RiskClients (Code Char(6), Risk Char(1))",
                "CREATE TABLE RiskContacts (Name Char(10), ClientCode Char(6))",
                "INSERT INTO RiskClients VALUES ('DURAND', '3')",
                "INSERT INTO RiskClients VALUES ('MARTIN', '1')",
                "INSERT INTO RiskClients VALUES ('ALBERT', NULL)",
                "INSERT INTO RiskContacts VALUES ('Anna', 'DURAND')",
                "INSERT INTO RiskContacts VALUES ('Bob', 'MARTIN')",
                "INSERT INTO RiskContacts VALUES ('Chloe', 'ALBERT')",
                "INSERT INTO RiskContacts VALUES ('Dan', 'GONE')");
            var provider = GetProvider();
            var clients = provider.GetTable<RiskClient>("RiskClients");
            var query = from p in provider.GetTable<RiskContact>("RiskContacts")
                        orderby p.Name
                        select new
                        {
                            p.Name,
                            Risk = clients.Where(c => c.Code == p.ClientCode).Select(c => c.Risk).FirstOrDefault()
                        };

            AssertLookup(Sql(provider, query));
            // A blank reads as it does in the client's own row
            var blank = clients.Where(c => c.Code == "ALBERT").ToList().Single().Risk;
            Assert.Equal(new[] { Risk.High, Risk.Low, blank, null }, query.ToList().Select(r => r.Risk));
        }

        [Fact]
        public void Lookup_CountOfTheList_DoesNotReadIt()
        {
            var provider = GetProvider();
            var rows = OrderRows(provider);

            Assert.Equal(3, rows.Count());
            Assert.DoesNotContain("Customers", Sql(provider, rows.Select(r => r.OrderId)));
        }
    }
}

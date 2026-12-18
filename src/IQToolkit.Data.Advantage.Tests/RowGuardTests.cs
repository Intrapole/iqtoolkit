using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace IQToolkit.Data.Advantage.Tests
{
    /// <summary>
    /// <see cref="AdvantageQueryProvider.GuardRows"/>: a grid's provider stops a query that returns rows it cannot hold.
    /// ADS Local Server returned one rental without end through its client join where the client index was written in
    /// Windows order (a site without an ADS server): the list froze, then ran out of memory. No Log here: Release
    /// builds run without one.
    /// </summary>
    public class RowGuardTests
    {
        public class CustomerLine
        {
            public int CustomerId { get; set; }
            public string Name { get; set; }
            public decimal Total { get; set; }
        }

        public class CodeLine
        {
            public string Type { get; set; }
            public string Code { get; set; }
            public string Libelle { get; set; }
        }

        private static (AdvantageQueryProvider Provider, List<QueryFailedEventArgs> Failures) NewProvider()
        {
            TestSetup.EnsureDatabase();
            var provider = new AdvantageQueryProvider($"Data Source={TestSetup.DataDir};ServerType={TestSetup.ServerType};TableType=CDX;ShowDeleted=False;Pooling=False;");
            var failures = new List<QueryFailedEventArgs>();
            provider.QueryFailed += (s, e) => failures.Add(e);
            return (provider, failures);
        }

        // A list keyed by customer whose join returns customer 1 twice (two orders)
        private static IQueryable<CustomerLine> CustomerLines(AdvantageQueryProvider provider)
        {
            return from c in provider.GetTable<Customer>("Customers")
                   from o in provider.GetTable<Order>("Orders")
                   where o.CustomerId == c.CustomerId
                   select new CustomerLine { CustomerId = c.CustomerId, Name = c.Name, Total = o.Total };
        }

        [Fact]
        public void SameKeyTwice_StopsTheQuery_AndReportsIt()
        {
            var (provider, failures) = NewProvider();
            provider.GuardRows(typeof(CustomerLine), nameof(CustomerLine.CustomerId));

            var thrown = Assert.Throws<TooManyRowsException>(() => CustomerLines(provider).ToList());

            Assert.Equal(RowCheck.SameKeyTwice, thrown.Reason);
            Assert.Equal("1", thrown.Row);
            var failure = Assert.Single(failures);
            Assert.Same(thrown, failure.Exception);
            Assert.Contains("Customers", failure.CommandText);
        }

        [Fact]
        public void WithoutGuard_TheSameQueryReturnsItsRows()
        {
            var (provider, failures) = NewProvider();

            Assert.Equal(3, CustomerLines(provider).ToList().Count);
            Assert.Empty(failures);
        }

        [Fact]
        public void RowsOfAnotherType_AreNotCompared()
        {
            var (provider, failures) = NewProvider();
            provider.GuardRows(typeof(CustomerLine), nameof(CustomerLine.CustomerId));

            // The grid's other queries: keys alone, a column's values
            Assert.Equal(3, CustomerLines(provider).Select(l => l.CustomerId).ToList().Count);
            Assert.Empty(failures);
        }

        [Fact]
        public void BlankKeys_AreNotCompared()
        {
            var (provider, failures) = NewProvider();
            provider.GuardRows(typeof(CodeLine), nameof(CodeLine.Code));

            // AssocCodes holds 11 countries without a code
            var countries = provider.GetTable<AssocCode>("AssocCodes")
                .Where(c => c.Type == "PAYS")
                .Select(c => new CodeLine { Type = c.Type, Code = c.Code, Libelle = c.Libelle })
                .ToList();

            Assert.Equal(13, countries.Count);
            Assert.Empty(failures);
        }

        [Fact]
        public void KeysThatDifferByALeadingBlank_AreTwoKeys()
        {
            var key = RowCheck.KeyReader(typeof(CodeLine), new[] { nameof(CodeLine.Code) });

            Assert.Equal("SCENE", key(new CodeLine { Code = "SCENE   " }));
            Assert.Equal(" SCENE", key(new CodeLine { Code = " SCENE  " }));
            Assert.Null(key(new CodeLine { Code = "    " }));
        }

        [Fact]
        public void Take_RowsUpToItsCount_Pass()
        {
            var (provider, failures) = NewProvider();
            provider.GuardRows(typeof(CustomerLine), nameof(CustomerLine.CustomerId));
            var customers = provider.GetTable<Customer>("Customers");
            int count = 2;

            Assert.Equal(2, customers.OrderBy(c => c.CustomerId).Take(count).ToList().Count);
            Assert.Equal(2, customers.OrderBy(c => c.CustomerId).Take(2).Select(c => c.Name).ToList().Count);
            Assert.Equal(3, customers.Take(50).ToList().Count);
            // The grid's page: a keyed row type under a Take
            Assert.Equal(2, CustomerLines(provider).Where(l => l.CustomerId > 1 || l.Total < 150).OrderBy(l => l.Total).Take(2).ToList().Select(l => l.CustomerId).Distinct().Count());
            Assert.Empty(failures);
        }

        [Fact]
        public void RowCheck_StopsAtTheRowOverTheTake()
        {
            var check = new RowCheck(2, null);
            check.Add("a");
            check.Add("a");

            var thrown = Assert.Throws<TooManyRowsException>(() => check.Add("a"));

            Assert.Equal(RowCheck.OverTake, thrown.Reason);
            Assert.Equal("row 3 of Take(2)", thrown.Row);
        }

        [Fact]
        public void RowCheck_NamesTheKeyOfTheRowOverTheTake()
        {
            var check = new RowCheck(1, RowCheck.KeyReader(typeof(CodeLine), new[] { "Type", "Code" }));
            check.Add(new CodeLine { Type = "PAYS", Code = "FR " });
            // No key at all: counted, not compared
            var blank = new CodeLine();

            var thrown = Assert.Throws<TooManyRowsException>(() => check.Add(new CodeLine { Type = "PAYS", Code = "BE" }));
            Assert.Equal("row 2 of Take(1), key PAYS/BE", thrown.Row);
            Assert.Null(RowCheck.KeyReader(typeof(CodeLine), new[] { "Type", "Code" })(blank));
            Assert.Equal("PAYS/FR", RowCheck.KeyReader(typeof(CodeLine), new[] { "Type", "Code" })(new CodeLine { Type = "PAYS", Code = "FR " }));
        }

        [Fact]
        public void RootTake_IsReadThroughTheOperatorsThatKeepTheRowCount()
        {
            var (provider, _) = NewProvider();
            var customers = provider.GetTable<Customer>("Customers");
            int count = 7;

            Assert.Equal(5, RowCheck.RootTake(customers.Take(5).Expression));
            Assert.Equal(7, RowCheck.RootTake(customers.Where(c => c.City == "London").OrderBy(c => c.Name).Take(count).Expression));
            Assert.Equal(5, RowCheck.RootTake(customers.Take(5).Select(c => c.Name).Expression));
            Assert.Equal(5, RowCheck.RootTake(customers.Take(5).OrderBy(c => c.Name).ThenBy(c => c.City).Where(c => c.City != null).Skip(1).Expression));

            Assert.Null(RowCheck.RootTake(customers.Expression));
            Assert.Null(RowCheck.RootTake(customers.Select(c => c.Name).Expression));
            // Each of the five customers brings its orders
            Assert.Null(RowCheck.RootTake(customers.Take(5).SelectMany(c => c.Orders).Expression));
            Assert.Null(RowCheck.RootTake(customers.Take(5).GroupBy(c => c.City).Expression));
        }
    }
}

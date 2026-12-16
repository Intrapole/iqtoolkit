using System;
using System.Collections.Generic;
using System.Linq;
using Advantage.Data.Provider;
using IQToolkit.Data.Mapping;
using Xunit;
using Xunit.Abstractions;

namespace IQToolkit.Data.Advantage.Tests
{
    /// <summary>
    /// A page sorted or filtered on a looked-up value (the client's name of a rental) is one SELECT TOP, sorted on the
    /// column's name: in a derived table ADS computes every lookup of every row before the TOP (27 s for 207,000 rentals,
    /// 2.7 s as one SELECT). The rows and their order must stay those of the derived table, which the grid's jumps and a
    /// whole list still use.
    /// </summary>
    public class SortedLookupTests
    {
        // Above SortedLookupFlattener.MostRows: the derived table
        private const int WholeList = 5000;

        private readonly ITestOutputHelper _output;

        public SortedLookupTests(ITestOutputHelper output)
        {
            _output = output;
            TestSetup.EnsureDatabase();
            CreateRentals();
        }

        [Table(Name = "Rentals")]
        public class Rental
        {
            [Column(IsPrimaryKey = true, DbType = "Char(4)")]
            public string Number { get; set; }
            [Column(DbType = "Char(6)")]
            public string ClientCode { get; set; }
            [Column(DbType = "Char(10)")]
            public string Phone { get; set; }
            public DateTime? DateOut { get; set; }
            [Column(DbType = "Char(5)")]
            public string HourOut { get; set; }
            public decimal Amount { get; set; }
            [Column(DbType = "Text")]
            public string Notes { get; set; }

            [CompositeField(DateMember = nameof(DateOut), TimeMember = nameof(HourOut))]
            public DateTime? Out => DateOut?.Add(TimeSpan.TryParse(HourOut, out var hour) ? hour : TimeSpan.Zero);

            [Association(KeyMembers = nameof(ClientCode), RelatedKeyMembers = nameof(RentalClient.Code))]
            public RentalClient Client { get; set; }
        }

        [Table(Name = "RentalClients")]
        public class RentalClient
        {
            [Column(IsPrimaryKey = true, DbType = "Char(6)")]
            public string Code { get; set; }
            [Column(DbType = "Char(20)")]
            public string Name { get; set; }
            [Column(DbType = "Char(20)")]
            public string City { get; set; }
            [Column(DbType = "Char(10)")]
            public string Phone { get; set; }
            public DateTime? Since { get; set; }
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

        private static void CreateRentals()
        {
            Execute(
                "CREATE TABLE Rentals (Number Char(4), ClientCode Char(6), Phone Char(10), DateOut Date, HourOut Char(5), Amount Numeric(10,2), Notes Memo)",
                "CREATE TABLE RentalClients (Code Char(6), Name Char(20), City Char(20), Phone Char(10), Since Date)",
                "INSERT INTO RentalClients VALUES ('DURAND', 'Durand', 'Paris', '01', '2020-05-01')",
                "INSERT INTO RentalClients VALUES ('MARTIN', 'Martin', 'Lyon', '02', '2019-01-01')",
                "INSERT INTO RentalClients VALUES ('ALBERT', 'Albert', NULL, NULL, NULL)",
                "INSERT INTO RentalClients VALUES ('DUPE', 'Dupe', 'Lille', '04', NULL)",
                "INSERT INTO RentalClients VALUES ('DUPE', 'Dupe', 'Lille', '04', NULL)",
                "INSERT INTO Rentals VALUES ('0001', 'MARTIN', '', '2026-01-03', '10:00', 10, 'first')",
                "INSERT INTO Rentals VALUES ('0002', 'DURAND', '99', '2026-01-01', '09:00', 0, '')",
                "INSERT INTO Rentals VALUES ('0003', '', '', NULL, NULL, NULL, NULL)",
                "INSERT INTO Rentals VALUES ('0004', 'ALBERT', '', '2026-01-02', '08:00', 30, 'fourth')",
                "INSERT INTO Rentals VALUES ('0005', 'DUPE', '', NULL, NULL, 40, 'fifth')",
                "INSERT INTO Rentals VALUES ('0006', 'MARTIN', '12', '2026-01-03', '09:00', NULL, NULL)",
                "INSERT INTO Rentals VALUES ('0007', 'GONE', '', '2026-01-05', '', 70, NULL)",
                "INSERT INTO Rentals VALUES ('0008', 'MARTIN', '', NULL, '', 5, 'eighth')");
        }

        private static AdvantageQueryProvider GetProvider()
        {
            return AdvantageQueryProvider.Create($"Data Source={TestSetup.DataDir};ServerType={TestSetup.ServerType};TableType=CDX;ShowDeleted=False;TrimTrailingSpaces=True;");
        }

        public class RentalRow
        {
            public string Number { get; set; }
            public string ClientCode { get; set; }
            public string ClientName { get; set; }
            public string ClientCity { get; set; }
            public string Phone { get; set; }
            public bool OtherRentals { get; set; }
            public DateTime? DateOut { get; set; }
            public DateTime? Out { get; set; }
            public DateTime? ClientSince { get; set; }
            public decimal Amount { get; set; }
            public string Notes { get; set; }

            public override string ToString() => string.Join("|", Number, ClientCode, ClientName, ClientCity, Phone, OtherRentals, Out, ClientSince, Amount, Notes);
        }

        // The projection of a PCSLib list
        private static IQueryable<RentalRow> Rows(AdvantageQueryProvider provider)
        {
            var clients = provider.GetTable<RentalClient>("RentalClients");
            var rentals = provider.GetTable<Rental>("Rentals");
            return from r in rentals
                   where r.Number != "0000"
                   select new RentalRow
                   {
                       Number = r.Number,
                       ClientCode = r.ClientCode,
                       ClientName = clients
                           .Where(c => c.Code == r.ClientCode && c.Code.StartsWith(r.ClientCode.Trim()) && !string.IsNullOrEmpty(r.ClientCode))
                           .Select(c => c.Name).FirstOrDefault(),
                       ClientCity = clients
                           .Where(c => c.Code == r.ClientCode && !string.IsNullOrEmpty(r.ClientCode))
                           .Max(c => c.City.Trim()),
                       Phone = !string.IsNullOrEmpty(r.Phone) ? r.Phone
                           : clients.Where(c => c.Code == r.ClientCode && !string.IsNullOrEmpty(r.ClientCode)).Max(c => c.Phone.Trim()),
                       OtherRentals = rentals.Any(o => o.ClientCode == r.ClientCode && o.Number != r.Number),
                       DateOut = r.DateOut,
                       Out = r.Out,
                       ClientSince = clients.Where(c => c.Code == r.ClientCode && !string.IsNullOrEmpty(r.ClientCode)).Max(c => c.Since),
                       Amount = r.Amount,
                       Notes = r.Notes,
                   };
        }

        private string Sql(AdvantageQueryProvider provider, IQueryable query)
        {
            var sql = provider.GetQueryText(query.Expression);
            _output.WriteLine(sql);
            return sql;
        }

        private static bool IsOneSelect(string sql) => !System.Text.RegularExpressions.Regex.IsMatch(sql, @"FROM\s*\(");

        private static string OrderBy(string sql) => sql.Substring(sql.LastIndexOf("ORDER BY", StringComparison.Ordinal)).Split('\r', '\n')[0];

        private static string[] Numbers(IQueryable<RentalRow> query) => query.ToList().Select(r => r.Number).ToArray();

        // ---------------------------------------------------------------- one SELECT

        [Fact]
        public void SortedOnLookup_IsOneSelectSortedOnItsName()
        {
            var provider = GetProvider();
            var query = Rows(provider).OrderBy(r => r.ClientName).ThenBy(r => r.Number).Take(5);

            var sql = Sql(provider, query);
            Assert.True(IsOneSelect(sql));
            Assert.Equal("ORDER BY [c0], IFNULL(t0.[Number], t0.[Number])", OrderBy(sql));
            // A code stored twice gives its rental once; no client comes first
            Assert.Equal(new[] { "0003", "0007", "0004", "0005", "0002" }, Numbers(query));
        }

        [Fact]
        public void SortedOnLookup_StartAt_IsOneSelect()
        {
            var provider = GetProvider();
            var query = Rows(provider).OrderByDescending(r => r.ClientName).ThenByDescending(r => r.Number).Skip(2).Take(3);

            var sql = Sql(provider, query);
            Assert.True(IsOneSelect(sql));
            Assert.Contains("TOP 3 START AT 3", sql);
            Assert.Equal("ORDER BY [c0] DESC, IFNULL(t0.[Number], t0.[Number]) DESC", OrderBy(sql));
            Assert.Equal(new[] { "0001", "0002", "0005" }, Numbers(query));
        }

        // ADS refuses a subquery in ORDER BY, and a column's name inside an expression there: the value gets a column
        [Fact]
        public void SortedOnExpressionHoldingALookup_SelectsTheExpression()
        {
            var provider = GetProvider();
            var query = Rows(provider).OrderBy(r => r.Phone).ThenBy(r => r.Number).Take(8);

            var sql = Sql(provider, query);
            Assert.True(IsOneSelect(sql));
            Assert.StartsWith("ORDER BY [sort], ", OrderBy(sql));
            Assert.Equal(new[] { "0003", "0007", "0004", "0001", "0008", "0005", "0006", "0002" }, Numbers(query));
        }

        [Fact]
        public void FilteredOnLookup_RepeatsItInTheWhere()
        {
            var provider = GetProvider();
            var query = Rows(provider).Where(r => r.ClientName.Contains("art")).OrderBy(r => r.DateOut).ThenBy(r => r.Number).Take(5);

            var sql = Sql(provider, query);
            Assert.True(IsOneSelect(sql));
            Assert.Equal("ORDER BY IFNULL(t0.[DateOut], t0.[DateOut]), IFNULL(t0.[Number], t0.[Number])", OrderBy(sql));
            Assert.Equal(new[] { "0008", "0001", "0006" }, Numbers(query));
        }

        [Fact]
        public void FilteredAndSortedOnLookups_KeepsTheParameters()
        {
            var provider = GetProvider();
            var query = Rows(provider).Where(r => r.ClientCity == "Lyon" && r.Number != "0006" && r.OtherRentals)
                .OrderByDescending(r => r.ClientName).ThenByDescending(r => r.Number).Take(5);

            Assert.True(IsOneSelect(Sql(provider, query)));
            Assert.Equal(new[] { "0008", "0001" }, Numbers(query));
        }

        // How a grid reads the rows of a page once it has their keys
        [Fact]
        public void RowsByKey_FilteredOnLookup_IsOneSelect()
        {
            var provider = GetProvider();
            var keys = new List<string> { "0001", "0002", "0006" };
            var query = Rows(provider).Where(r => r.ClientName.StartsWith("Mar")).Where(r => keys.Contains(r.Number));

            Assert.True(IsOneSelect(Sql(provider, query)));
            Assert.Equal(new[] { "0001", "0006" }, Numbers(query).OrderBy(n => n).ToArray());
        }

        [Fact]
        public void FirstRow_SortedOnLookup()
        {
            var provider = GetProvider();
            Assert.Equal("0004", Rows(provider).Where(r => r.ClientName != null).OrderBy(r => r.ClientName).ThenBy(r => r.Number).First().Number);
        }

        // ---------------------------------------------------------------- the derived table's rows, in its order

        public static IEnumerable<object[]> Sorts()
        {
            var sorts = new Dictionary<string, Func<IQueryable<RentalRow>, IQueryable<RentalRow>>>
            {
                ["name"] = q => q.OrderBy(r => r.ClientName).ThenBy(r => r.Number),
                ["name desc"] = q => q.OrderByDescending(r => r.ClientName).ThenByDescending(r => r.Number),
                ["name, date"] = q => q.OrderBy(r => r.ClientName).ThenBy(r => r.DateOut).ThenBy(r => r.Number),
                ["name desc, date desc"] = q => q.OrderByDescending(r => r.ClientName).ThenByDescending(r => r.DateOut).ThenByDescending(r => r.Number),
                ["name, date and hour"] = q => q.OrderBy(r => r.ClientName).ThenBy(r => r.Out).ThenBy(r => r.Number),
                ["name desc, date"] = q => q.OrderByDescending(r => r.ClientName).ThenBy(r => r.DateOut).ThenBy(r => r.Number),
                ["name, amount"] = q => q.OrderBy(r => r.ClientName).ThenBy(r => r.Amount).ThenBy(r => r.Number),
                ["city, name"] = q => q.OrderBy(r => r.ClientCity).ThenBy(r => r.ClientName).ThenBy(r => r.Number),
                ["phone"] = q => q.OrderBy(r => r.Phone).ThenBy(r => r.Number),
                ["phone desc"] = q => q.OrderByDescending(r => r.Phone).ThenByDescending(r => r.Number),
                ["client since"] = q => q.OrderBy(r => r.ClientSince).ThenBy(r => r.Number),
                ["others"] = q => q.OrderBy(r => r.OtherRentals).ThenBy(r => r.Number),
                ["code filtered on name"] = q => q.Where(r => r.ClientName != null).OrderBy(r => r.ClientCode).ThenBy(r => r.Number),
            };
            return sorts.Select(s => new object[] { s.Key, s.Value });
        }

        [Theory]
        [MemberData(nameof(Sorts))]
        public void Page_IsTheStartOfTheWholeList(string name, Func<IQueryable<RentalRow>, IQueryable<RentalRow>> sort)
        {
            var provider = GetProvider();
            _output.WriteLine(name);
            var whole = sort(Rows(provider)).Take(WholeList);
            Assert.False(IsOneSelect(Sql(provider, whole)));
            var expected = whole.ToList().Select(r => r.ToString()).ToArray();
            Assert.True(expected.Length >= 6);

            Sql(provider, sort(Rows(provider)).Take(5));
            Assert.Equal(expected.Take(5), sort(Rows(provider)).Take(5).ToList().Select(r => r.ToString()));
            Assert.Equal(expected.Skip(3).Take(3), sort(Rows(provider)).Skip(3).Take(3).ToList().Select(r => r.ToString()));
        }

        // ---------------------------------------------------------------- left as they are

        [Fact]
        public void KeysOnly_HasNoLookupToSpare()
        {
            var provider = GetProvider();
            var query = Rows(provider).OrderBy(r => r.ClientName).ThenBy(r => r.Number).Skip(1).Take(3).Select(r => r.Number);

            Assert.False(IsOneSelect(Sql(provider, query)));
            Assert.Equal(new[] { "0007", "0004", "0005" }, query.ToList().ToArray());
        }

        // ADS puts the derived table's NULLs first in both directions there
        [Fact]
        public void AscendingAndDescendingTogether_KeepTheDerivedTable()
        {
            var provider = GetProvider();
            Assert.False(IsOneSelect(Sql(provider, Rows(provider).OrderByDescending(r => r.ClientName).ThenBy(r => r.Number).Take(3))));
        }

        // An empty numeric is before the zeros in the derived table, among them otherwise
        [Fact]
        public void NumericColumnBesideTheLookup_KeepsTheDerivedTable()
        {
            var provider = GetProvider();
            Assert.False(IsOneSelect(Sql(provider, Rows(provider).OrderBy(r => r.ClientName).ThenBy(r => r.Amount).ThenBy(r => r.Number).Take(3))));
        }

        // A client without a date and a rental without a client are one blank in the derived table, two otherwise
        [Fact]
        public void SortedOnALookedUpDate_KeepsTheDerivedTable()
        {
            var provider = GetProvider();
            Assert.False(IsOneSelect(Sql(provider, Rows(provider).OrderBy(r => r.ClientSince).ThenBy(r => r.Number).Take(3))));
        }

        [Fact]
        public void LookupsRepeatedInTheWhere_KeepTheDerivedTable()
        {
            var provider = GetProvider();
            var query = Rows(provider)
                .Where(r => r.ClientName.Contains("a") || r.ClientName.Contains("b") || r.ClientName.Contains("c") || r.ClientCity.Contains("a"))
                .OrderBy(r => r.ClientName).ThenBy(r => r.Number).Take(3);

            Assert.False(IsOneSelect(Sql(provider, query)));
            Assert.Equal(new[] { "0004", "0002", "0001" }, Numbers(query));
        }

        [Fact]
        public void PageUnderAnAssociationsJoin_StaysCorrect()
        {
            var provider = GetProvider();
            var rentals = provider.GetTable<Rental>("Rentals");
            var query = rentals.Where(r => r.Number != "0000")
                .Select(r => new
                {
                    r.Number,
                    r.Client.City,
                    Others = rentals.Count(o => o.ClientCode == r.ClientCode),
                    Last = rentals.Where(o => o.ClientCode == r.ClientCode).Max(o => o.Number)
                })
                .Where(r => r.Number != "0005")
                .OrderByDescending(r => r.Last).ThenByDescending(r => r.Number).Take(4);

            Sql(provider, query);
            Assert.Equal(new[] { "0008|Lyon|3", "0006|Lyon|3", "0001|Lyon|3", "0007||1" }, query.ToList().Select(r => $"{r.Number}|{r.City}|{r.Others}").ToArray());
        }

        [Fact]
        public void DistinctAndCount_StayCorrect()
        {
            var provider = GetProvider();
            var names = Rows(provider).Select(r => r.ClientName).Distinct().OrderBy(n => n).Take(10);

            Sql(provider, names);
            Assert.Equal(new[] { null, "Albert", "Dupe", "Durand", "Martin" }, names.ToList().ToArray());
            Assert.Equal(3, Rows(provider).OrderBy(r => r.ClientName).Take(3).Count());
        }
    }
}

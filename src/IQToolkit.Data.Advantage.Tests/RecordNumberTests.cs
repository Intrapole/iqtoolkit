using System;
using System.Linq;
using Advantage.Data.Provider;
using IQToolkit.Data.Mapping;
using Xunit;
using Xunit.Abstractions;

namespace IQToolkit.Data.Advantage.Tests
{
    /// <summary>
    /// A property mapped on the record number is a column like any other in the query, written RECNO(alias) on a table and
    /// by its name on a derived table.
    /// </summary>
    public class RecordNumberTests
    {
        private readonly ITestOutputHelper _output;

        public RecordNumberTests(ITestOutputHelper output)
        {
            _output = output;
            TestSetup.EnsureDatabase();
            Execute(
                "CREATE TABLE RecContacts (Name Char(10), ClientCode Char(6), Phone Char(10))",
                "CREATE TABLE RecClients (Code Char(6), Name Char(20), City Char(20), Phone Char(10))",
                "INSERT INTO RecClients VALUES ('MARTIN', 'Martin', 'Lyon', '02')",
                "INSERT INTO RecClients VALUES ('DURAND', 'Durand', 'Paris', '01')",
                "INSERT INTO RecContacts VALUES ('Zoe', 'MARTIN', '')",
                "INSERT INTO RecContacts VALUES ('Anna', 'DURAND', '99')",
                "INSERT INTO RecContacts VALUES ('Anna', 'MARTIN', '')",
                "INSERT INTO RecContacts VALUES ('', '', '')",
                "INSERT INTO RecContacts VALUES ('Anna', 'DURAND', '99')");
        }

        [Table(Name = "RecContacts")]
        public class Contact
        {
            [RecordNumber]
            public int RecordNumber { get; set; }
            [Column(DbType = "Char(10)")]
            public string Name { get; set; }
            [Column(DbType = "Char(6)")]
            public string ClientCode { get; set; }
            [Column(DbType = "Char(10)")]
            public string Phone { get; set; }

            [Association(KeyMembers = nameof(ClientCode), RelatedKeyMembers = nameof(RecordNumberTests.Client.Code))]
            public Client Client { get; set; }
        }

        [Table(Name = "RecClients")]
        public class Client
        {
            [RecordNumber]
            public int RecordNumber { get; set; }
            [Column(IsPrimaryKey = true, DbType = "Char(6)")]
            public string Code { get; set; }
            [Column(DbType = "Char(20)")]
            public string Name { get; set; }
            [Column(DbType = "Char(20)")]
            public string City { get; set; }
            [Column(DbType = "Char(10)")]
            public string Phone { get; set; }
        }

        public class ContactRow
        {
            public int RecordNumber { get; set; }
            public string Name { get; set; }
            public string ClientName { get; set; }
            public string ClientCity { get; set; }
            public string Phone { get; set; }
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

        protected virtual AdvantageQueryProvider GetProvider()
        {
            return AdvantageQueryProvider.Create($"Data Source={TestSetup.DataDir};ServerType={TestSetup.ServerType};TableType=CDX;ShowDeleted=False;TrimTrailingSpaces=True;");
        }

        // The projection of a PCSLib list: two lookups and the client's number for a contact without one
        private static IQueryable<ContactRow> Rows(AdvantageQueryProvider provider)
        {
            var clients = provider.GetTable<Client>("RecClients");
            return from p in provider.GetTable<Contact>("RecContacts")
                   select new ContactRow
                   {
                       RecordNumber = p.RecordNumber,
                       Name = p.Name,
                       ClientName = clients.Where(c => c.Code == p.ClientCode && !string.IsNullOrEmpty(p.ClientCode)).Max(c => c.Name.Trim()),
                       ClientCity = clients.Where(c => c.Code == p.ClientCode && !string.IsNullOrEmpty(p.ClientCode)).Max(c => c.City.Trim()),
                       Phone = !string.IsNullOrEmpty(p.Phone) ? p.Phone
                           : clients.Where(c => c.Code == p.ClientCode && !string.IsNullOrEmpty(p.ClientCode)).Max(c => c.Phone.Trim()),
                   };
        }

        private string Sql(AdvantageQueryProvider provider, IQueryable query)
        {
            var sql = TestSetup.WithRecno(provider.GetQueryText(query.Expression));
            _output.WriteLine(sql);
            return sql;
        }

        private static int[] Numbers(IQueryable<ContactRow> rows) => rows.ToList().Select(r => r.RecordNumber).ToArray();

        [Fact]
        public void Entity_IsReadWithItsRecordNumber()
        {
            var provider = GetProvider();
            var contacts = provider.GetTable<Contact>("RecContacts");

            Assert.Matches(@"RECNO\(t\d+\)", Sql(provider, contacts));
            Assert.Equal(new[] { 1, 2, 3, 4, 5 }, contacts.ToList().Select(c => c.RecordNumber).ToArray());
            Assert.Equal("MARTIN", contacts.Single(c => c.RecordNumber == 3).ClientCode);
        }

        // The grid adds its key to every sort: records 2 and 5 hold the same values
        [Fact]
        public void Page_SortedOnAColumnThenTheRecord_OrdersEqualRows()
        {
            var provider = GetProvider();
            var rows = Rows(provider).OrderBy(r => r.Name).ThenBy(r => r.RecordNumber);

            Assert.Matches(@"ORDER BY t\d+\.\[Name\], \(RECNO\(t\d+\) \+ 0\)", Sql(provider, rows.Take(3)));
            Assert.Equal(new[] { 4, 2, 3 }, Numbers(rows.Take(3)));
            Assert.Equal(new[] { 5, 1 }, Numbers(rows.Skip(3).Take(3)));
            Assert.Equal(new[] { 1, 5, 3, 2, 4 }, Numbers(Rows(provider).OrderByDescending(r => r.Name).ThenByDescending(r => r.RecordNumber)));
        }

        // SortedLookupTests: one SELECT, so that ADS computes the other lookups for the page only. A numeric column beside
        // the looked-up one keeps the derived table; the record number does not, as it is never empty.
        [Fact]
        public void Page_SortedOnALookupThenTheRecord_IsOneSelectInTheOrderOfTheDerivedTable()
        {
            var provider = GetProvider();
            var rows = Rows(provider).OrderBy(r => r.ClientName).ThenBy(r => r.RecordNumber);

            var sql = Sql(provider, rows.Take(128));
            Assert.Matches(@"ORDER BY \[\w+\], IFNULL\(RECNO\(t\d+\), RECNO\(t\d+\)\)", sql);
            Assert.DoesNotMatch(@"FROM \(", sql);
            Assert.Contains("FROM (", Sql(provider, rows.Take(5000)));
            Assert.Equal(new[] { 4, 2, 5, 1, 3 }, Numbers(rows.Take(5000)));
            Assert.Equal(new[] { 4, 2, 5, 1, 3 }, Numbers(rows.Take(128)));
            Assert.Equal(new[] { 5, 1 }, Numbers(rows.Skip(2).Take(2)));
        }

        // The grid reads its jumps as keys, then the rows of these keys
        [Fact]
        public void Rows_AreReadByTheirRecordNumbers()
        {
            var provider = GetProvider();
            var numbers = new[] { 5, 3 };
            var byChain = Rows(provider).Where(r => r.RecordNumber == 5 || r.RecordNumber == 3);
            var byList = Rows(provider).Where(r => numbers.Contains(r.RecordNumber));

            Sql(provider, byChain);
            Assert.Equal(new[] { 3, 5 }, Numbers(byChain).OrderBy(n => n).ToArray());
            Assert.Equal(new[] { 3, 5 }, Numbers(byList).OrderBy(n => n).ToArray());
        }

        [Fact]
        public void Join_NamesTheTableOfEachRecordNumber()
        {
            var provider = GetProvider();
            var pairs = provider.GetTable<Contact>("RecContacts")
                .Where(p => p.ClientCode == "DURAND")
                .OrderBy(p => p.Client.Name).ThenBy(p => p.RecordNumber)
                .Select(p => new { Contact = p.RecordNumber, Client = p.Client.RecordNumber });

            Sql(provider, pairs);
            Assert.Equal(new[] { "2-2", "5-2" }, pairs.ToList().Select(p => p.Contact + "-" + p.Client).ToArray());
        }

        // UPDATE and DELETE name no alias
        [Fact]
        public void Writes_NeverSetIt_AndCanNameOneRecord()
        {
            var provider = GetProvider();
            var contacts = provider.GetTable<Contact>("RecContacts");

            contacts.Delete(p => p.RecordNumber == 2);
            Assert.Equal(new[] { 1, 3, 4, 5 }, contacts.ToList().Select(p => p.RecordNumber).ToArray());

            contacts.Insert(new Contact { RecordNumber = 99, Name = "Luc", ClientCode = "DURAND", Phone = "" });
            Assert.Equal(6, contacts.Single(p => p.Name == "Luc").RecordNumber);
        }

        [Fact]
        public void Update_OfAWholeEntity_LeavesItOut()
        {
            var provider = GetProvider();
            var clients = provider.GetTable<Client>("RecClients");
            var client = clients.Single(c => c.Code == "DURAND");
            client.City = "Nantes";
            client.RecordNumber = 77;

            clients.Update(client);

            Assert.Equal("2 Nantes", clients.Where(c => c.Code == "DURAND").ToList().Select(c => c.RecordNumber + " " + c.City).Single());
        }
    }
}

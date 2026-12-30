using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Advantage.Data.Provider;
using IQToolkit.Data.Mapping;
using Xunit;

namespace IQToolkit.Data.Advantage.Tests
{
    /// <summary>
    /// <see cref="AdvantageQueryProvider.FirstCopyPerRow"/>: the rows of <see cref="FirstCopyLookupTests"/>, from a join
    /// that reads the related table through its index instead of building it whole.
    /// </summary>
    public class FirstCopyPerRowTests : FirstCopyLookupTests
    {
        protected override AdvantageQueryProvider GetProvider()
        {
            var provider = base.GetProvider();
            provider.FirstCopyPerRow = true;
            return provider;
        }

        [Fact]
        public override void CodeStoredTwice_SqlKeepsTheLowestRecordNumber()
        {
            var provider = GetProvider();
            var query = provider.GetTable<LookupParent>("LookupParents")
                .Select(p => new { p.ParentId, Categorie = p.CategorieCode.Libelle });

            var sql = TestSetup.WithRecno(provider.GetQueryText(query.Expression));

            // Joined as a table, not as a derived table, and each row looks for its own code
            Assert.Matches(@"LEFT OUTER JOIN \[LookupCodes\] AS (t\d+)", sql);
            Assert.Matches(@"RECNO\((t\d+)\) IN \(\s*SELECT MIN\(RECNO\((t\d+)\)\)[^)]*?FROM \[LookupCodes\] AS \2\s+WHERE [\s\S]*?\2\.\[Code\] = \1\.\[Code\]", sql);
            Assert.DoesNotContain("GROUP BY", sql);
        }
    }

    /// <summary>The same with the record number ADS 10 and 11 are sent.</summary>
    public class FirstCopyPerRowOlderSqlTests : FirstCopyPerRowTests
    {
        protected override AdvantageQueryProvider GetProvider() => TestSetup.WithOlderSql(base.GetProvider());
    }

    /// <summary>
    /// The queries of the WebServices: one row or one page of a table, with a contact found by two fields and the
    /// collection of its contacts. The contacts map their own record number, as LocClt does.
    /// </summary>
    public class FirstCopyPerRowPageTests
    {
        [Table(Name = "PageClients")]
        public class PageClient
        {
            [Column(IsPrimaryKey = true, DbType = "Char(10)")]
            public string Code { get; set; }
            [Column(DbType = "Char(10)")]
            public string Principal { get; set; }

            [Association(KeyMembers = "Principal,Code", RelatedKeyMembers = "Contact,Client")]
            public PageContact ContactPrincipal { get; set; }
            [Association(KeyMembers = "Code", RelatedKeyMembers = "Client")]
            public System.Collections.Generic.ICollection<PageContact> Contacts { get; set; }
        }

        [Table(Name = "PageContacts")]
        public class PageContact
        {
            [RecordNumber]
            public int RecordNumber { get; set; }
            [Column(DbType = "Char(10)")]
            public string Client { get; set; }
            [Column(DbType = "Char(10)")]
            public string Contact { get; set; }
            [Column(DbType = "Char(20)")]
            public string Nom { get; set; }
        }

        public FirstCopyPerRowPageTests()
        {
            TestSetup.EnsureDatabase();
            Run("CREATE TABLE PageClients (Code Char(10), Principal Char(10))",
                "CREATE TABLE PageContacts (Client Char(10), Contact Char(10), Nom Char(20))",
                "INSERT INTO PageClients VALUES ('C1', 'MARTIN')",
                "INSERT INTO PageClients VALUES ('C2', 'MARTIN')",
                "INSERT INTO PageClients VALUES ('C3', '')",
                "INSERT INTO PageClients VALUES ('C4', 'ABSENT')",
                "INSERT INTO PageContacts VALUES ('C2', 'MARTIN', 'Martin de C2')",
                "INSERT INTO PageContacts VALUES ('C1', 'MARTIN', 'Martin, premier')",
                "INSERT INTO PageContacts VALUES ('C1', 'MARTIN', 'Martin, copie')",
                "INSERT INTO PageContacts VALUES ('C1', 'DURAND', 'Durand')",
                "INSERT INTO PageContacts VALUES ('C3', '', 'Sans code')",
                "INSERT INTO PageContacts VALUES ('C3', '', 'Sans code non plus')");
        }

        private static void Run(params string[] statements)
        {
            using (var connection = new AdsConnection($"Data Source={TestSetup.DataDir};ServerType={TestSetup.ServerType};TableType=CDX;ShowDeleted=False;Pooling=False;"))
            using (var command = connection.CreateCommand())
            {
                connection.Open();
                foreach (var statement in statements)
                {
                    command.CommandText = statement;
                    command.ExecuteNonQuery();
                }
            }
        }

        private static AdvantageQueryProvider GetProvider(bool perRow, StringWriter log = null, TimeSpan? checkLifetime = null, string folder = null)
        {
            var provider = AdvantageQueryProvider.Create($"Data Source={folder ?? TestSetup.DataDir};ServerType={TestSetup.ServerType};TableType=CDX;ShowDeleted=False;TrimTrailingSpaces=True;");
            provider.FirstCopyPerRow = perRow;
            provider.CopiesCheckLifetime = checkLifetime;
            provider.Log = log;
            return provider;
        }

        private static string[] Rows(IQueryable<PageClient> clients) => clients
            .Select(c => new { c.Code, Nom = c.ContactPrincipal.Nom, Contacts = c.Contacts.Select(p => p.Nom).ToList() })
            .ToList()
            .Select(c => $"{c.Code}: {c.Nom} / {string.Join(", ", c.Contacts.OrderBy(n => n))}")
            .ToArray();

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Page_EachClientOnce_WithTheFirstCopyOfItsContact(bool perRow)
        {
            var clients = GetProvider(perRow).GetTable<PageClient>("PageClients");

            Assert.Equal(new[]
            {
                "C1: Martin, premier / Durand, Martin, copie, Martin, premier",
                "C2: Martin de C2 / Martin de C2",
                "C3:  / Sans code, Sans code non plus",
            }, Rows(clients.OrderBy(c => c.Code).Take(3)));
        }

        [Theory]
        [InlineData("C1", "Martin, premier")]
        [InlineData("C2", "Martin de C2")]
        [InlineData("C3", null)]
        [InlineData("C4", null)]
        public void OneClient_HasTheFirstCopyOfItsContact(string code, string nom)
        {
            var client = GetProvider(perRow: true).GetTable<PageClient>("PageClients")
                .Where(c => c.Code == code)
                .Select(c => new { c.Code, Nom = c.ContactPrincipal.Nom })
                .FirstOrDefault();

            Assert.Equal(code, client.Code);
            Assert.Equal(nom, client.Nom);
        }

        private static int ChecksIn(StringWriter log) => Regex.Matches(log.ToString(), @"-- SQL \(copies check\)").Count;

        [Fact]
        public void CopiesCheck_SharedByTheProvidersOfTheProcess_UntilItExpires()
        {
            string[] Read(TimeSpan? lifetime, out int checks)
            {
                var log = new StringWriter();
                var rows = GetProvider(true, log, lifetime).GetTable<PageClient>("PageClients")
                    .Where(c => c.Code == "C2" || c.Code == "C4")
                    .Select(c => new { c.Code, c.ContactPrincipal.Nom }).ToList();
                checks = ChecksIn(log);
                return rows.Select(r => r.Code + " " + r.Nom).OrderBy(r => r).ToArray();
            }
            var expected = new[] { "C2 Martin de C2", "C4 " };
            Run("DELETE FROM PageContacts WHERE Nom = 'Martin, copie'");

            Assert.Equal(expected, Read(TimeSpan.Zero, out int first));
            Assert.Equal(expected, Read(TimeSpan.FromHours(1), out int shared));
            Assert.Equal(expected, Read(null, out int alone));
            Assert.Equal((1, 0, 1), (first, shared, alone));

            // The answer is "none" for as long as it lasts, then the new copy is seen
            Run("INSERT INTO PageContacts VALUES ('C2', 'MARTIN', 'Copie de C2')");
            Assert.Equal(new[] { "C2 Copie de C2", "C2 Martin de C2", "C4 " }, Read(TimeSpan.FromHours(1), out _));
            Assert.Equal(expected, Read(TimeSpan.Zero, out _));
            Assert.Equal(expected, Read(TimeSpan.FromHours(1), out _));
        }

        [Fact]
        public void CopiesCheck_ThatFails_IsAskedAgain()
        {
            // Another connection string than the other tests, whose answers would be found
            var folder = TestSetup.DataDir + "\\";
            Run("DROP TABLE PageContacts");
            var clients = GetProvider(true, null, TimeSpan.FromHours(1), folder).GetTable<PageClient>("PageClients");
            Assert.ThrowsAny<Exception>(() => clients.Select(c => new { c.Code, c.ContactPrincipal.Nom }).ToList());

            Run("CREATE TABLE PageContacts (Client Char(10), Contact Char(10), Nom Char(20))",
                "INSERT INTO PageContacts VALUES ('C1', 'MARTIN', 'Martin')");
            var again = GetProvider(true, null, TimeSpan.FromHours(1), folder).GetTable<PageClient>("PageClients");
            Assert.Equal("Martin", again.Where(c => c.Code == "C1").Select(c => new { c.ContactPrincipal.Nom }).First().Nom);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using static IQToolkit.Data.Advantage.Tests.Culprits;

namespace IQToolkit.Data.Advantage.Tests
{
    /// <summary>
    /// What Locasyst does when a table holds what it should not (Culprits.AddWrongData): a client, article, contact or
    /// rental id stored twice, a code stored twice under its type, an article without a code. Customers' tables have them.
    /// </summary>
    public class LocasystWrongDataTests
    {
        public LocasystWrongDataTests()
        {
            TestSetup.EnsureDatabase();
            Culprits.Create();
            Culprits.AddWrongData();
        }

        private static List<string> Sorted(IEnumerable<string> values) => values.OrderBy(v => v, StringComparer.Ordinal).ToList();

        // XBrowserBase.IsCodeStoredTwice
        private static bool IsCodeStoredTwice(IQueryable<string> codes)
        {
            return codes.GroupBy(code => code).Where(same => same.Count() > 1).Select(same => same.Key).Take(1).ToList().Count > 0;
        }

        public class ClientRow
        {
            public int RecordNumber { get; set; }
            public string CODECLT { get; set; }
            public string Nom { get; set; }
        }

        private static IQueryable<ClientRow> ClientRows(AdvantageQueryProvider provider)
        {
            return provider.GetTable<LocClt>().Select(c => new ClientRow { RecordNumber = c.RecordNumber, CODECLT = c.IdTiers, Nom = c.Nom });
        }

        // The client and article lists ask at opening whether a code is stored twice, and take the record number as the
        // grid's key when one is: the two rows then show, each once.
        [Fact]
        public void DoubledCode_TheListKeysOnTheRecordNumber_AndShowsBothRows()
        {
            var provider = Culprits.Provider();
            Assert.True(IsCodeStoredTwice(provider.GetTable<LocClt>().Select(c => c.IdTiers)));
            // The article list leaves out the articles without a code
            var coded = provider.GetTable<LocArt>().Where(a => a.CodeArticle != null && a.CodeArticle.Trim() != "");
            Assert.Equal(6, coded.Count());
            Assert.Equal(7, provider.GetTable<LocArt>().Count());
            Assert.True(IsCodeStoredTwice(coded.Select(a => a.CodeArticle)));

            // The grid's provider stops a query that returns a key twice (XBrowserBase.NewInstantSource)
            var grid = Culprits.Provider();
            grid.GuardRows(typeof(ClientRow), nameof(ClientRow.RecordNumber));
            var rows = ClientRows(grid);
            Assert.Equal(6, rows.Count());
            var keys = rows.OrderBy(r => r.Nom).ThenBy(r => r.RecordNumber).Select(r => r.RecordNumber).Skip(0).Take(201).ToList();
            Assert.Equal(6, keys.Distinct().Count());

            // XClientBrowser: the record numbers of a code, then the page's rows by their keys
            string code = "DUPONT";
            var numbers = provider.GetTable<LocClt>().Where(c => c.IdTiers == code && c.IdTiers.StartsWith(code)).Select(c => c.RecordNumber).ToList();
            Assert.Equal(2, numbers.Count);
            int first = numbers.Min(), second = numbers.Max();
            var page = rows.Where(r => r.RecordNumber == first || r.RecordNumber == second).ToList();
            Assert.Equal(new[] { "Dupont & Fils", "Dupont en double" }, Sorted(page.Select(r => r.Nom)));
        }

        // Keyed on the code, the grid could not tell the two rows apart: its provider stops the query at the second one
        [Fact]
        public void DoubledCode_KeyedOnTheCode_StopsTheQuery()
        {
            var grid = Culprits.Provider();
            grid.GuardRows(typeof(ClientRow), nameof(ClientRow.CODECLT));

            var thrown = Assert.Throws<TooManyRowsException>(() => ClientRows(grid).ToList());

            Assert.Equal(RowCheck.SameKeyTwice, thrown.Reason);
            Assert.Contains("DUPONT", thrown.Row);
        }

        public class RentalRow
        {
            public string Numero { get; set; }
            public string IdClient { get; set; }
            public string ClientNom { get; set; }
        }

        // The rental list is always keyed on the rental number: two rentals with one number stop its query the same way
        [Fact]
        public void DoubledRentalNumber_StopsTheRentalListsQuery()
        {
            var grid = Culprits.Provider();
            grid.GuardRows(typeof(RentalRow), nameof(RentalRow.Numero));
            var rows = grid.GetTable<LocGen>().Select(l => new RentalRow { Numero = l.NumeroLocation, IdClient = l.IdClient });

            Assert.Equal(7, rows.Count());
            var thrown = Assert.Throws<TooManyRowsException>(() => rows.OrderByDescending(r => r.Numero).Take(128).ToList());
            Assert.Equal(RowCheck.SameKeyTwice, thrown.Reason);
            Assert.Contains("226000001", thrown.Row);
        }

        // A rental whose client code is stored twice stays one row, with the name of the first of the two clients
        [Fact]
        public void DoubledClient_ARentalStaysOneRow_WithTheFirstClientsName()
        {
            var provider = Culprits.Provider();
            var clients = provider.GetTable<LocClt>();

            // XLocBrowser reads the client's name by a lookup
            var rows = provider.GetTable<LocGen>().Select(l => new RentalRow
            {
                Numero = l.NumeroLocation,
                IdClient = l.IdClient,
                ClientNom = clients.Where(c => c.IdTiers == l.IdClient && c.IdTiers.StartsWith(l.IdClient.Trim()) && !string.IsNullOrEmpty(l.IdClient))
                    .Select(c => c.Nom).FirstOrDefault(),
            });
            var all = rows.ToList();
            Assert.Equal(7, all.Count);
            Assert.Equal(new[] { "Dupont & Fils" }, all.Where(r => r.IdClient == "DUPONT").Select(r => r.ClientNom));
            Assert.Equal(7, rows.Count());
            Assert.Equal(7, rows.OrderBy(r => r.ClientNom).ThenBy(r => r.Numero).Take(128).ToList().Count);
            Assert.Equal(1, rows.Count(r => r.ClientNom == "Dupont & Fils"));
            Assert.Equal(0, rows.Count(r => r.ClientNom == "Dupont en double"));

            // XStrtBrowser and the web services read it through the association
            var joined = provider.GetTable<LocGen>().Select(l => new RentalRow { Numero = l.NumeroLocation, IdClient = l.IdClient, ClientNom = l.Client.Nom }).ToList();
            Assert.Equal(7, joined.Count);
            Assert.Equal(new[] { "Dupont & Fils" }, joined.Where(r => r.IdClient == "DUPONT").Select(r => r.ClientNom));
        }

        public class ArticleRow
        {
            public int RecordNumber { get; set; }
            public string Groupe { get; set; }
        }

        // A code stored twice under its type: each article keeps one row, with the label of the first copy, as VO shows it
        [Fact]
        public void DoubledCodeInTheCodeTable_AnArticleStaysOneRow_WithTheFirstLabel()
        {
            var rows = Culprits.Provider().GetTable<LocArt>().Select(a => new ArticleRow { RecordNumber = a.RecordNumber, Groupe = a.GroupeCodif.Libelle });

            var all = rows.ToList();
            Assert.Equal(7, all.Count);
            Assert.Equal(7, all.Select(r => r.RecordNumber).Distinct().Count());
            Assert.Equal(3, all.Count(r => r.Groupe == "Sonorisation"));
            Assert.Equal(7, rows.Count());
            Assert.Equal(3, rows.Count(r => r.Groupe == "Sonorisation"));
            Assert.Equal(0, rows.Count(r => r.Groupe == "Son en double"));
        }

        // XContactBrowser: a client stored twice does not double its contacts; a contact stored twice is two rows
        [Fact]
        public void DoubledClient_DoesNotDoubleItsContacts()
        {
            var provider = Culprits.Provider();
            var clients = provider.GetTable<LocClt>();

            List<string> Contacts(string me)
            {
                var contacts = provider.GetTable<LocPer>().Where(p => p.IdTiers == null || p.IdTiers != "UTIL");
                var followedCodes = clients.Where(c => c.IdUtilisateurSuivi == me).Select(c => c.IdTiers);
                return Sorted(contacts.Where(p => followedCodes.Contains(p.IdTiers)).Select(p => p.Nom).ToList());
            }

            // DUPONT is followed by BM, its double by ZZ
            Assert.Equal(new[] { "Anne", "Anne en double", "Bob", "Chloé" }, Contacts("BM"));
            Assert.Equal(new[] { "Anne", "Anne en double", "Bob", "Dan" }, Contacts("ZZ"));
        }

        // A write that names the row by its code alone changes the two rows and says so: the web services, which expect
        // one row changed, refuse on that count
        [Fact]
        public void Write_ByADoubledCode_ReportsTwoRows()
        {
            var provider = Culprits.Provider();

            Assert.Equal(2, provider.GetTable<LocClt>().UpdatePartial(c => c.IdTiers == "DUPONT", c => new LocClt { IdUtilisateurSuivi = "XX" }));
            Assert.Equal(2, provider.GetTable<LocGen>().UpdatePartial(l => l.NumeroLocation == "226000001", l => new LocGen { IdUtilisateurSuivi = "XX" }));
            Assert.Equal(1, provider.GetTable<LocClt>().UpdatePartial(c => c.IdTiers == "MARTIN", c => new LocClt { IdUtilisateurSuivi = "XX" }));
        }

        // XClientBrowser.DeleteClient names the row by its record number and its code: only that one is changed and deleted
        [Fact]
        public void Write_ByRecordNumberAndCode_TouchesThatRowOnly()
        {
            var clients = Culprits.Provider().GetTable<LocClt>();
            string code = "DUPONT";
            int second = clients.Where(c => c.IdTiers == code && c.IdTiers.StartsWith(code)).Select(c => c.RecordNumber).ToList().Max();

            Assert.Equal(1, clients.UpdatePartial(
                c => c.RecordNumber == second && c.IdTiers == code && c.IdTiers.StartsWith(code),
                c => new LocClt { IdUtilisateurModification = "~BM" }));
            Assert.Equal(new[] { "BM", "~BM" }, Sorted(clients.Where(c => c.IdTiers == code && c.IdTiers.StartsWith(code)).Select(c => c.IdUtilisateurModification).ToList()));

            Assert.Equal(1, Updatable.Delete(clients, c => c.RecordNumber == second && c.IdTiers == code && c.IdTiers.StartsWith(code)));
            Assert.Equal(new[] { "Dupont & Fils" }, clients.Where(c => c.IdTiers == code && c.IdTiers.StartsWith(code)).Select(c => c.Nom).ToList());
            Assert.Equal(5, clients.Count());
        }

        // The web services read "the" rental of a number with Single: two rentals with that number are an error, not one
        // of the two taken in silence
        [Fact]
        public void ReadingTheRentalOfADoubledNumber_Fails()
        {
            var rentals = Culprits.Provider().GetTable<LocGen>();

            Assert.Throws<InvalidOperationException>(() => rentals.Where(l => l.NumeroLocation == "226000001").Single());
            Assert.Throws<InvalidOperationException>(() => rentals.Where(l => l.NumeroLocation == "226000001").SingleOrDefault());
            Assert.Equal("226000002", rentals.Where(l => l.NumeroLocation == "226000002").Single().NumeroLocation);
        }
    }
}

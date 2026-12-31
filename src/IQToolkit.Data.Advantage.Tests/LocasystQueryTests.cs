using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;
using static IQToolkit.Data.Advantage.Tests.Culprits;

namespace IQToolkit.Data.Advantage.Tests
{
    /// <summary>
    /// Queries copied from Locasyst's lists (PCSLib\Views) and web services, on the Culprits data set. Each test names the
    /// place it copies: when that code changes shape, its test changes with it.
    /// </summary>
    public class LocasystQueryTests
    {
        public LocasystQueryTests()
        {
            TestSetup.EnsureDatabase();
            Culprits.Create();
        }

        private static List<string> Sorted(IEnumerable<string> values) => values.OrderBy(v => v, StringComparer.Ordinal).ToList();

        // XBrowserBase.IsCodeStoredTwice: asked by the client, article and invoice lists each time they open
        private static bool IsCodeStoredTwice(IQueryable<string> codes)
        {
            return codes.GroupBy(code => code).Where(same => same.Count() > 1).Select(same => same.Key).Take(1).ToList().Count > 0;
        }

        [Fact]
        public void DuplicateCheck_OfAListAtOpening()
        {
            var provider = Culprits.Provider();

            Assert.False(IsCodeStoredTwice(provider.GetTable<LocClt>().Select(c => c.IdTiers)));
            Assert.True(IsCodeStoredTwice(provider.GetTable<LocCode>().Select(c => c.Code)));

            // XFactureBrowser.EveryNumberIsUnique
            Assert.Empty(provider.GetTable<FacGen>()
                .Where(f => !string.IsNullOrEmpty(f.NumeroFacture))
                .GroupBy(f => f.NumeroFacture)
                .Where(sameNumber => sameNumber.Count() > 1)
                .Select(sameNumber => sameNumber.Key)
                .Take(1)
                .ToList());
            Assert.Equal(new[] { "DUPONT" }, provider.GetTable<LocPer>()
                .Where(p => !string.IsNullOrEmpty(p.IdTiers))
                .GroupBy(p => p.IdTiers)
                .Where(sameCode => sameCode.Count() > 1)
                .Select(sameCode => sameCode.Key)
                .Take(1)
                .ToList());
        }

        public class SeenRow
        {
            public string Numero { get; set; }
            public bool NonVue { get; set; }
        }

        // XLocBrowser "non vue": the rental's oldest history row was written by someone else and is not marked seen
        [Fact]
        public void History_OldestRowOfARental_NotSeen()
        {
            var provider = Culprits.Provider();
            var history = provider.GetTable<LocHist>();
            string user = Culprits.Me;
            var rows = provider.GetTable<LocGen>().Select(l => new SeenRow
            {
                Numero = l.NumeroLocation,
                NonVue = history.Any(h => h.NumeroLocation == l.NumeroLocation && !h.VU
                    && (string.IsNullOrEmpty(h.IdUtilisateurModification) || h.IdUtilisateurModification != user)
                    && !history.Any(o => o.NumeroLocation == h.NumeroLocation && (o.DateModification < h.DateModification
                        || (o.DateModification == h.DateModification && o.HEUREMAJ.CompareTo(h.HEUREMAJ) < 0))))
            });

            var notSeen = rows.ToList().Where(r => r.NonVue).Select(r => r.Numero);
            Assert.Equal(new[] { "226000001", "226000004", "226000006" }, Sorted(notSeen));
            // The grid: a page sorted on the number, and the column's filter
            Assert.Equal(new[] { true, false, true, false, false, true }, rows.OrderByDescending(r => r.Numero).Take(128).ToList().Select(r => r.NonVue));
            Assert.Equal(3, rows.Count(r => r.NonVue == true));
            Assert.Equal(3, rows.Count(r => r.NonVue == false));
        }

        // XFactureBrowser and XLivraisonBrowser leave out the rows without a number
        [Fact]
        public void CompareTo_LeavesOutBlankNumbers()
        {
            var provider = Culprits.Provider();

            Assert.Equal(new[] { "F0001", "F0002" },
                Sorted(provider.GetTable<FacGen>().Where(f => f.NumeroFacture.CompareTo("") > 0).Select(f => f.NumeroFacture).ToList()));
            Assert.Equal(new[] { "L00000001", "L00000002" },
                Sorted(provider.GetTable<FacLiv>().Where(l => l.NUMLIV.CompareTo("") > 0 && l.NUMLIV.CompareTo("zzzzz") < 0).Select(l => l.NUMLIV).ToList()));
        }

        // XContactBrowser: the contacts of the clients I follow, as an IN on a sub-select
        [Fact]
        public void Contacts_OfTheClientsIFollow()
        {
            var provider = Culprits.Provider();
            var clients = provider.GetTable<LocClt>();
            var contacts = provider.GetTable<LocPer>().Where(p => p.IdTiers == null || p.IdTiers != "UTIL");
            Assert.Equal(new[] { "Anne", "Bob", "Chloé", "Dan", "Sans client" }, Sorted(contacts.Select(p => p.Nom).ToList()));

            var me = Culprits.Me;
            var followedCodes = clients.Where(c => c.IdUtilisateurSuivi == me).Select(c => c.IdTiers);
            contacts = contacts.Where(p => followedCodes.Contains(p.IdTiers));

            Assert.Equal(new[] { "Anne", "Bob", "Chloé" }, Sorted(contacts.Select(p => p.Nom).ToList()));
            Assert.Equal(3, contacts.Count());
        }

        public class QuoteRow
        {
            public string NUMDEV { get; set; }
            public string StatutLivraison { get; set; }
        }

        // XDevisBrowser and XFactureBrowser: the status of the quote's last delivery, or of all of them when they have no number
        [Fact]
        public void DeliveryStatus_OfTheLastDelivery()
        {
            var provider = Culprits.Provider();
            var deliveries = provider.GetTable<FacLiv>();
            var rows = provider.GetTable<FacDev>().Select(d => new QuoteRow
            {
                NUMDEV = d.NUMDEV,
                StatutLivraison = deliveries
                    .Where(l => l.NUMDEV == d.NUMDEV && (l.NUMLIV == deliveries.Where(m => m.NUMDEV == d.NUMDEV).Max(m => m.NUMLIV)
                        || deliveries.Where(m => m.NUMDEV == d.NUMDEV).Max(m => m.NUMLIV) == null))
                    .Max(l => (string.IsNullOrEmpty(l.STATUT) ? "Non préparé"
                            : l.STATUT == "2" ? "A préparer"
                            : l.STATUT == "3" ? "Prépa en cours"
                            : l.STATUT == "4" ? "Modification"
                            : l.STATUT == "5" ? "Préparé/manqu."
                            : l.STATUT == "6" ? "Préparé"
                            : l.STATUT == "7" ? "Livr. en cours"
                            : l.STATUT == "8" ? "Livré"
                            : l.STATUT)
                        + (string.IsNullOrEmpty(l.NUMFAC) ? "" : "/Fact.")
                        + (string.IsNullOrEmpty(l.NUMLIV) ? "" : " (" + l.NUMLIV + ")")),
            });

            var status = rows.ToList().ToDictionary(r => r.NUMDEV, r => (r.StatutLivraison ?? "").Trim());
            Assert.Equal(("Préparé/Fact. (L00000002)", "Prépa en cours", ""), (status["D1"], status["D2"], status["D3"]));
            // The grid filters and sorts on the label
            Assert.Equal(new[] { "D2" }, rows.Where(r => r.StatutLivraison == "Prépa en cours").ToList().Select(r => r.NUMDEV));
            Assert.Equal(3, rows.OrderBy(r => r.StatutLivraison).ThenBy(r => r.NUMDEV).Take(128).ToList().Count);
        }

        public class PriceRow
        {
            public string Code { get; set; }
            public double PrixJour { get; set; }
        }

        // XArticleBrowser.RentalPrice: the dated price in force today, else the article's own
        [Fact]
        public void RentalPrice_InForceToday()
        {
            var provider = Culprits.Provider();
            var today = DateTime.Today;
            var datedPrices = provider.GetTable<LocArtPx>();
            var rows = provider.GetTable<LocArt>().Select(a => new PriceRow
            {
                Code = a.CodeArticle,
                PrixJour = datedPrices.Any(d => d.CodeArticle == a.CodeArticle && d.CodeArticle.StartsWith(a.CodeArticle.Trim()) && d.DateDebut <= today)
                    ? datedPrices.Where(p => p.CodeArticle == a.CodeArticle && p.CodeArticle.StartsWith(a.CodeArticle.Trim())
                            && p.DateDebut == datedPrices.Where(d => d.CodeArticle == a.CodeArticle && d.CodeArticle.StartsWith(a.CodeArticle.Trim()) && d.DateDebut <= today).Max(d => d.DateDebut))
                        .Max(p => p.TarifLocation1)
                    : a.TarifLocation1,
            });

            var price = rows.ToList().ToDictionary(r => r.Code, r => r.PrixJour);
            // ECL-002 has no dated price: it keeps its own, not its accent twin's 80
            Assert.Equal((12.5, 8d, 80d, 5d, 0.001), (price["ECL-001"], price["ECL-002"], price["ÉCL-002"], price["SON_01"], price["son-02"]));
            Assert.Equal(new[] { "ÉCL-002", "ECL-001" }, rows.OrderByDescending(r => r.PrixJour).Take(2).ToList().Select(r => r.Code));
        }

        // XFacSavBrowser: the client of the repair's invoice, a join inside the row's sub-select
        [Fact]
        public void InvoiceClient_ReadThroughAJoin()
        {
            var provider = Culprits.Provider();
            var invoices = provider.GetTable<FacGen>();
            var clients = provider.GetTable<LocClt>();
            var rows = provider.GetTable<LocSav>().Select(s => new
            {
                s.CodeArticle,
                ClientFacture = (from f in invoices
                                 join c in clients on f.IdTiers equals c.IdTiers
                                 where f.NumeroFacture == s.NUMFAC && f.NumeroFacture.StartsWith(s.NUMFAC.Trim()) && !string.IsNullOrEmpty(s.NUMFAC)
                                 select c.Nom).FirstOrDefault(),
            });

            var client = rows.ToList().ToDictionary(r => r.CodeArticle, r => r.ClientFacture ?? "");
            Assert.Equal(("Dupont & Fils", "Élan Événements", "", ""), (client["ECL-001"], client["SON_01"], client["son-02"], client["ECL-002"]));
        }

        // The find panel sends '_' for a letter that may carry an accent, and counts on it standing for any character
        [Fact]
        public void Contains_TakesAnUnderscoreForAnyCharacter()
        {
            var clients = Culprits.Provider().GetTable<LocClt>();

            Assert.Equal(new[] { "DUP", "DUPONT" }, Sorted(clients.Where(c => c.Nom.ToUpper().Contains("D_P")).Select(c => c.IdTiers).ToList()));
            Assert.Equal(new[] { "ÉLAN" }, clients.Where(c => c.Nom.ToUpper().Contains("_LAN _V_NEMENTS")).Select(c => c.IdTiers).ToList());
            Assert.Equal(new[] { "_USER_" }, clients.Where(c => c.IdTiers.Contains("_USER_")).Select(c => c.IdTiers).ToList());
        }

        public class PaymentRow
        {
            public int RecordNumber { get; set; }
            public DateTime? DateReglement { get; set; }
            public bool Historique { get; set; }
            public bool Annule { get; set; }
        }

        // XReglementBrowser: "__" or "_A" at the 9th place of the code, found by position because LIKE takes '_' for any character
        [Fact]
        public void IndexOf_FindsUnderscoresAtTheirPlace()
        {
            var rows = Culprits.Provider().GetTable<FacReg>().Select(r => new PaymentRow
            {
                RecordNumber = r.RecordNumber,
                DateReglement = r.DateReglement,
                Historique = !string.IsNullOrEmpty(r.CODEREG) && r.CODEREG.IndexOf("__") == 8,
                Annule = !string.IsNullOrEmpty(r.CODEREG) && r.CODEREG.IndexOf("_A") == 8,
            });

            var all = rows.OrderBy(r => r.RecordNumber).ToList();
            Assert.Equal(new[] { false, true, false, false, false }, all.Select(r => r.Historique));
            Assert.Equal(new[] { false, false, true, false, false }, all.Select(r => r.Annule));
            // The filter the list opens with
            var shown = rows.Where(r => (r.Historique == false && r.Annule == false) || r.DateReglement < new DateTime(2019, 1, 1));
            Assert.Equal(new[] { 1, 2, 4, 5 }, shown.OrderBy(r => r.RecordNumber).ToList().Select(r => r.RecordNumber));
            Assert.Equal(4, shown.Count());
        }

        // XArticleBrowser's tooltip: four prices read as an array
        [Fact]
        public void Prices_ReadAsAnArray()
        {
            var provider = Culprits.Provider();
            var today = DateTime.Today;

            double[] Tariffs(string codeArticle) =>
                provider.GetTable<LocArtPx>()
                    .Where(p => p.CodeArticle == codeArticle && p.CodeArticle.StartsWith(codeArticle) && p.DateDebut <= today)
                    .OrderByDescending(p => p.DateDebut)
                    .Take(1)
                    .Select(p => new[] { p.TarifLocation1, p.TarifLocation2, p.TarifLocation3, p.TarifLocation4 })
                    .ToList()
                    .FirstOrDefault()
                ?? provider.GetTable<LocArt>()
                    .Where(a => a.CodeArticle == codeArticle && a.CodeArticle.StartsWith(codeArticle))
                    .Select(a => new[] { a.TarifLocation1, a.Poids })
                    .ToList()
                    .FirstOrDefault();

            Assert.Equal(new[] { 12.5, 13.5, 14.5, 15.5 }, Tariffs("ECL-001"));
            Assert.Equal(new[] { 8d, 0d }, Tariffs("ECL-002"));
            Assert.Null(Tariffs("NONE"));
        }

        public class ClientDto
        {
            public string IdTiers { get; set; }
            public string Nom { get; set; }
            public DateTime? DTModification { get; set; }
            public Risque? Risque { get; set; }
        }

        // The web services' list routes (GridifyMapsterIncludeHelper.FetchInternal): count of the sorted query, then
        // projection, then the page
        [Fact]
        public void WebServicePage_CountThenProjectionThenPage()
        {
            var clients = Culprits.Provider().GetTable<LocClt>();

            var filtered = clients.Where(c => c.IdUtilisateurSuivi == "BM").OrderBy(c => c.Nom);
            Assert.Equal(2, filtered.Count());
            var page = filtered.Select(c => new ClientDto { IdTiers = c.IdTiers, Nom = c.Nom, DTModification = c.DTModification, Risque = c.Risque })
                .Skip(1).Take(1).ToList().Single();
            Assert.Equal(("DUPONT", "Dupont & Fils", new DateTime(2026, 5, 1, 10, 15, 0), Risque.Faible), (page.IdTiers, page.Nom, page.DTModification.Value, page.Risque.Value));

            // Several sort fields, each in its direction
            Assert.Equal(new[] { "_USER_", "DUP", "DUPONT", "MARTIN", "ÉLAN" },
                clients.OrderBy(c => c.IdUtilisateurSuivi).ThenByDescending(c => c.RecordNumber).Select(c => c.IdTiers).ToList());

            // No sort asked: the first page is Skip(0), the next ones have no ORDER BY
            var unsorted = clients.Select(c => new ClientDto { IdTiers = c.IdTiers, Nom = c.Nom });
            Assert.Equal(5, unsorted.Skip(0).Take(50).ToList().Count);
            Assert.Equal(2, unsorted.Skip(2).Take(2).ToList().Count);
        }

        [Fact]
        public void WebService_SmallQueries()
        {
            var provider = Culprits.Provider();
            var codes = provider.GetTable<LocCode>();

            // TarifCalculService.GetIndexCoef: & and not &&
            string Coef(string codeGroupe) => codes.Where(lc => lc.Type == "GROUPE" & lc.Code == codeGroupe).Select(lc => lc.Coef).FirstOrDefault() ?? "1";
            Assert.Equal(("1.5", "1"), (Coef("SON"), Coef("NONE")));

            // AuthService: a no-break space tested on the server, because trimming removes it on the client
            int Users(string id) => codes.Where(x => x.Type == "UTIL" && x.Code == id && x.Coef != Culprits.NoBreakSpace).ToList().Count;
            Assert.Equal((1, 0), (Users("BM"), Users("ZZ")));

            // LocasystController: the last document whose path holds a text, by date and hour
            string text = "Dup";
            var last = provider.GetTable<LocClt>()
                .Where(c => c.IdUtilisateurSuivi == "BM" && c.Risque == Risque.Fort && c.Nom.Contains(text))
                .OrderByDescending(c => c.DTModification)
                .FirstOrDefault();
            Assert.Equal("DUP", last.IdTiers);
        }

        // The web services' availability query (DisponibiliteService), with its conditions in their order: the same
        // HasValue placed first in the list is refused by ADS (7200 / 2115)
        [Fact]
        public void WebService_Availability()
        {
            var rentals = Culprits.Provider().GetTable<LocGen>();
            string code = "MARTIN";
            DateTime? dateTop = new DateTime(2026, 6, 1);
            DateTime end = new DateTime(2026, 6, 4);

            Assert.Equal(new[] { "226000004" }, rentals
                .Where(x => x.IdClient == code
                    && x.StatutLocation.HasValue
                    && x.StatutLocation != LocGenStatut.Devis
                    && x.StatutLocation != LocGenStatut.Reservation
                    && x.DTDepart != null
                    && (x.DTDepart != null && x.DTDepart >= dateTop))
                .ToList().Select(x => x.NumeroLocation));

            Assert.Equal(new[] { "226000004" }, rentals
                .Where(x => x.IdClient == code
                    && x.StatutLocation == LocGenStatut.Location
                    && x.DateDepart.HasValue
                    && x.DateDepart.Value.Date < end
                    && x.TotalHt < x.TotalHt + 1)
                .ToList().Select(x => x.NumeroLocation));
        }

        // Locasyst reads each query's duration from the log's wording (PCSLib.Data QueryTimingWriter): a line
        // "-- SQL (outbound)", the statement with its tables in brackets, then "Query completed in" or "Query FAILED after"
        [Fact]
        public void Log_KeepsTheWordingLocasystReads()
        {
            var log = new StringWriter();
            var provider = Culprits.Provider();
            provider.Log = log;
            provider.EnableOutboundCommandLogging = true;

            provider.GetTable<LocClt>().Where(c => c.IdTiers == "DUPONT").ToList();

            var lines = log.ToString().Split(new[] { "\r\n", "\n" }, StringSplitOptions.None).ToList();
            int announced = lines.IndexOf("-- SQL (outbound)");
            Assert.True(announced >= 0, log.ToString());
            Assert.StartsWith("SELECT", lines[announced + 1]);
            Assert.Matches(@"FROM \[[^\]]*CulClt\]", log.ToString());
            Assert.Contains(lines, l => Regex.IsMatch(l, @"^Query completed in \d+ms"));

            var failing = new StringWriter();
            var broken = Culprits.Provider(Culprits.TablePaths(typeof(LocCode), Path.Combine(TestSetup.DataDir, "NoSuchFolder")));
            broken.Log = failing;
            broken.EnableOutboundCommandLogging = true;
            Assert.ThrowsAny<Exception>(() => broken.GetTable<LocCode>().ToList());
            Assert.Contains(failing.ToString().Split(new[] { "\r\n", "\n" }, StringSplitOptions.None), l => Regex.IsMatch(l, @"^Query FAILED after \d+ms"));
        }
    }
}

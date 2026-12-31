using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;
using static IQToolkit.Data.Advantage.Tests.Culprits;

namespace IQToolkit.Data.Advantage.Tests
{
    /// <summary>
    /// The column types and mapping of Locasyst's tables (PCSLib.Data), on the Culprits data set: logical columns,
    /// numbers of every width, memos, one-character enums, a path per table, many associations to one table.
    /// </summary>
    public class LocasystDataTypeTests
    {
        public LocasystDataTypeTests()
        {
            TestSetup.EnsureDatabase();
            Culprits.Create();
        }

        private static List<string> Sorted(IEnumerable<string> values) => values.OrderBy(v => v, StringComparer.Ordinal).ToList();

        private static List<string> Codes(IQueryable<LocArt> articles) => Sorted(articles.Select(a => a.CodeArticle).ToList());

        private static List<string> Numbers(IQueryable<LocGen> rentals) => Sorted(rentals.Select(l => l.NumeroLocation).ToList());

        public class ArticleRow
        {
            public string Code { get; set; }
            public bool Alias { get; set; }
        }

        [Fact]
        public void Logical_IsReadAndFiltered()
        {
            var articles = Culprits.Provider().GetTable<LocArt>();

            var all = articles.OrderBy(a => a.RecordNumber).ToList();
            Assert.Equal(new[] { false, false, true, false, true }, all.Select(a => a.EstAlias));
            Assert.Equal(new[] { true, false, false, true, true }, all.Select(a => a.Occasion));

            // The column alone, negated, and compared with a constant as the grid's "[Col] = False"
            Assert.Equal(new[] { "son-02", "ÉCL-002" }, Codes(articles.Where(a => a.EstAlias)));
            Assert.Equal(new[] { "ECL-001", "ECL-002", "SON_01" }, Codes(articles.Where(a => !a.EstAlias)));
            Assert.Equal(new[] { "ECL-002", "ÉCL-002" }, Codes(articles.Where(a => a.Occasion == false)));
            Assert.Equal(new[] { "ÉCL-002" }, Codes(articles.Where(a => a.EstAlias && !a.Occasion)));

            // In a list: projected, then filtered and counted on the projection
            var rows = articles.Select(a => new ArticleRow { Code = a.CodeArticle, Alias = a.EstAlias });
            Assert.Equal(2, rows.Count(r => r.Alias == true));
            Assert.Equal(3, rows.Where(r => r.Alias == false).Count());
            Assert.Equal(new[] { "son-02", "ÉCL-002" }, Sorted(rows.Where(r => r.Alias).ToList().Select(r => r.Code)));
        }

        [Fact]
        public void Numeric_OfEveryWidth_IsReadAsStored()
        {
            var articles = Culprits.Provider().GetTable<LocArt>();
            var byCode = articles.ToList().ToDictionary(a => a.CodeArticle);

            void Same(string code, double tarif, short quantite, double poids, sbyte preavis, long cumul, int stock)
            {
                var a = byCode[code];
                Assert.Equal((tarif, quantite, poids, preavis, cumul, stock), (a.TarifLocation1, a.Quantite, a.Poids, a.Preavis, a.Cumul, a.Stock));
            }
            Same("ECL-001", 12.5, 3, 1.2345, 2, 12345678901L, 100000);
            Same("ECL-002", 8, 0, 0, 0, 0, 0);
            Same("ÉCL-002", 80, 1, -1.5, -1, -5, -100);
            Same("SON_01", 99999.999, 9999, 999.9999, 99, 999999999999L, 999999);
            Same("son-02", 0.001, 12, 0.0001, 1, 1, 1);
        }

        [Fact]
        public void Numeric_IsFilteredSortedAndAggregated()
        {
            var articles = Culprits.Provider().GetTable<LocArt>();

            Assert.Equal(new[] { "ECL-001", "SON_01", "son-02" }, Codes(articles.Where(a => a.Stock > 0)));
            Assert.Equal(new[] { "ECL-001", "SON_01", "ÉCL-002" }, Codes(articles.Where(a => a.TarifLocation1 >= 12.5)));
            Assert.Equal(new[] { "ÉCL-002" }, Codes(articles.Where(a => a.Preavis < 0)));
            Assert.Equal(new[] { "ECL-001", "SON_01" }, Codes(articles.Where(a => a.Cumul > 10000000000L)));
            Assert.Equal(4, articles.Count(a => a.Quantite != 0));

            Assert.Equal(new[] { "SON_01", "ECL-001", "son-02", "ECL-002", "ÉCL-002" },
                articles.OrderByDescending(a => a.Poids).Select(a => a.CodeArticle).ToList());

            // The article list's casts inside MAX
            Assert.Equal(999999, articles.Max(a => (int?)a.Stock));
            Assert.Equal(999.9999, articles.Max(a => (double?)a.Poids));
            Assert.Null(articles.Where(a => a.CodeArticle == "NONE").Max(a => (int?)a.Stock));
            var perGroup = articles.Select(a => new { a.CodeArticle, Most = articles.Where(o => o.Groupe == a.Groupe).Max(o => (int?)o.Stock) }).ToList();
            Assert.Equal(100000, perGroup.Single(r => r.CodeArticle == "ECL-002").Most);
            Assert.Equal(999999, perGroup.Single(r => r.CodeArticle == "son-02").Most);
        }

        [Fact]
        public void Insert_ThenUpdate_WriteEveryType()
        {
            var articles = Culprits.Provider().GetTable<LocArt>();
            var created = new DateTime(2026, 7, 14, 6, 5, 0);

            Assert.Equal(1, articles.Insert(new LocArt
            {
                CodeArticle = "NEW-01", Designation = "Créé par le test", Groupe = "SON", Famille = "",
                EstAlias = true, Occasion = false,
                TarifLocation1 = 1234.567, Quantite = -12, Poids = 0.5, Preavis = -9, Cumul = -99999999999L, Stock = 42,
                Observations = "Une\r\ndeux", DTCreation = created,
            }));

            var read = articles.Where(a => a.CodeArticle == "NEW-01").ToList().Single();
            Assert.Equal(("Créé par le test", "SON", "", true, false), (read.Designation, read.Groupe, read.Famille ?? "", read.EstAlias, read.Occasion));
            Assert.Equal((1234.567, (short)-12, 0.5, (sbyte)-9, -99999999999L, 42), (read.TarifLocation1, read.Quantite, read.Poids, read.Preavis, read.Cumul, read.Stock));
            Assert.Equal("Une\r\ndeux", read.Observations);
            Assert.Equal(created, read.DTCreation);

            read.Designation = "Modifié";
            read.EstAlias = false;
            read.Occasion = true;
            read.TarifLocation1 = 0;
            read.Observations = null;
            read.DTCreation = created.AddDays(1);
            Assert.Equal(1, articles.Update(read));

            var again = articles.Where(a => a.CodeArticle == "NEW-01").ToList().Single();
            Assert.Equal(("Modifié", false, true, 0d, ""), (again.Designation, again.EstAlias, again.Occasion, again.TarifLocation1, again.Observations ?? ""));
            Assert.Equal(created.AddDays(1), again.DTCreation);
            Assert.Equal(6, articles.Count());
        }

        [Fact]
        public void Memo_IsReadAndTestedForBeingEmpty()
        {
            var provider = Culprits.Provider();
            var articles = provider.GetTable<LocArt>();

            Assert.Equal("Ligne 1\r\nLigne 2 éà", articles.Where(a => a.CodeArticle == "ECL-001").Select(a => a.Observations).FirstOrDefault());

            var filled = articles.Select(a => new ArticleRow { Code = a.CodeArticle, Alias = !string.IsNullOrEmpty(a.Observations) }).ToList();
            Assert.Equal(new[] { "ECL-001", "SON_01" }, Sorted(filled.Where(r => r.Alias).Select(r => r.Code)));

            var notes = provider.GetTable<LocGen>().Select(l => new { l.NumeroLocation, l.Notes }).ToList();
            Assert.Equal("Livrer tôt", notes.Single(n => n.NumeroLocation == "226000001").Notes);
            Assert.Equal("", notes.Single(n => n.NumeroLocation == "226000002").Notes ?? "");
        }

        public class RentalRow
        {
            public string Numero { get; set; }
            public string Libelle { get; set; }
        }

        [Fact]
        public void Enum_IsReadComparedAndLabelled()
        {
            var rentals = Culprits.Provider().GetTable<LocGen>();

            Assert.Equal(
                new LocGenStatut?[] { LocGenStatut.Devis, LocGenStatut.Reservation, LocGenStatut.Location, LocGenStatut.Location, LocGenStatut.NonDefini, LocGenStatut.Devis },
                rentals.OrderBy(l => l.NumeroLocation).ToList().Select(l => l.StatutLocation));

            Assert.Equal(new[] { "226000001", "226000006" }, Numbers(rentals.Where(l => l.StatutLocation == LocGenStatut.Devis)));
            Assert.Equal(new[] { "226000002", "226000003", "226000004" },
                Numbers(rentals.Where(l => l.StatutLocation == LocGenStatut.Reservation || l.StatutLocation == LocGenStatut.Location)));
            // A rental without a status is not a quote either
            Assert.Equal(new[] { "226000002", "226000003", "226000004", "226000005" }, Numbers(rentals.Where(l => l.StatutLocation != LocGenStatut.Devis)));

            // A list's label, filtered and sorted on as the grid does
            var rows = rentals.Select(l => new RentalRow
            {
                Numero = l.NumeroLocation,
                Libelle = l.StatutLocation == LocGenStatut.Devis ? "Devis" : l.StatutLocation == LocGenStatut.Reservation ? "Réservation" : "Autre",
            });
            Assert.Equal(new[] { "226000002" }, rows.Where(r => r.Libelle == "Réservation").ToList().Select(r => r.Numero));
            Assert.Equal(new[] { "226000003", "226000004", "226000005", "226000001", "226000006", "226000002" },
                rows.OrderBy(r => r.Libelle).ThenBy(r => r.Numero).ToList().Select(r => r.Numero));
        }

        // 'Ð' is read and written, and compared in memory only: Locasyst never sends it in a condition, where Local Server
        // refuses it without its Unicode files (7200 / 1500)
        [Fact]
        public void Enum_ValuesThatDifferByCase_AreToldApart()
        {
            var lines = Culprits.Provider().GetTable<LocDet>();

            Assert.Equal(
                new TypeLigne?[] { TypeLigne.Accessoire, TypeLigne.BlocTexteApres, TypeLigne.BlocTexteAvant, TypeLigne.VenteValorisee, TypeLigne.NonDefini, TypeLigne.NonDefini },
                lines.ToList().OrderBy(d => d.NumeroLocation, StringComparer.Ordinal).ThenBy(d => d.NumeroLigne, StringComparer.Ordinal).Select(d => d.TypeLigne));

            Assert.Equal(new[] { "Bloc après" }, lines.Where(d => d.TypeLigne == TypeLigne.BlocTexteApres).ToList().Select(d => d.Designation));
            Assert.Equal(new[] { "Bloc avant" }, lines.Where(d => d.TypeLigne == TypeLigne.BlocTexteAvant).ToList().Select(d => d.Designation));
        }

        [Fact]
        public void Enum_IsWritten()
        {
            var lines = Culprits.Provider().GetTable<LocDet>();

            Assert.Equal(1, lines.Insert(new LocDet { NumeroLocation = "226000003", NumeroLigne = "  1", TypeLigne = TypeLigne.VenteValorisee, Designation = "Ajoutée" }));
            Assert.Equal(1, lines.UpdatePartial(
                d => d.NumeroLocation == "226000001" && d.NumeroLigne == "  1",
                d => new LocDet { TypeLigne = TypeLigne.BlocTexteApres }));

            Assert.Equal(TypeLigne.VenteValorisee, lines.Where(d => d.NumeroLocation == "226000003").ToList().Single().TypeLigne);
            Assert.Equal(TypeLigne.BlocTexteApres, lines.Where(d => d.NumeroLocation == "226000001" && d.NumeroLigne == "  1").ToList().Single().TypeLigne);
        }

        [Fact]
        public void TablePaths_EachTableIsReadAndWrittenWhereItsPathSays()
        {
            // As a multi-depot site: the codes are shared in another folder
            var shared = Path.Combine(TestSetup.DataDir, "Commun");
            Directory.CreateDirectory(shared);
            Culprits.Execute(shared,
                Culprits.CreateCodes,
                "INSERT INTO CulCode VALUES ('GROUPE', 'SON', 'Son (commun)', '')",
                "INSERT INTO CulCode VALUES ('GROUPE', 'ECL', 'Lumière (commun)', '')");
            var provider = Culprits.Provider(Culprits.TablePaths(typeof(LocCode), shared));

            var labels = provider.GetTable<LocArt>().OrderBy(a => a.RecordNumber).Select(a => new { a.CodeArticle, Groupe = a.GroupeCodif.Libelle }).ToList();
            Assert.Equal(new[] { "Lumière (commun)", "Lumière (commun)", "Lumière (commun)", "Son (commun)", "Son (commun)" }, labels.Select(l => l.Groupe));
            Assert.Equal(2, provider.GetTable<LocCode>().Count());

            Assert.Equal(1, provider.GetTable<LocCode>().Insert(new LocCode { Type = "GROUPE", Code = "VID", Libelle = "Vidéo" }));
            Assert.Equal(3, provider.GetTable<LocCode>().Count());
            Assert.Equal(7, Culprits.Provider().GetTable<LocCode>().Count());
        }

        public class TenLabels
        {
            public string Code { get; set; }
            public string Groupe { get; set; }
            public string Famille { get; set; }
            public string L3 { get; set; }
            public string L4 { get; set; }
            public string L5 { get; set; }
            public string L6 { get; set; }
            public string L7 { get; set; }
            public string L8 { get; set; }
            public string L9 { get; set; }
            public string L10 { get; set; }
        }

        [Fact]
        public void TenAssociationsToTheCodes_EachReadsItsOwnType()
        {
            var rows = Culprits.Provider().GetTable<LocArt>().Select(a => new TenLabels
            {
                Code = a.CodeArticle,
                Groupe = a.GroupeCodif.Libelle,
                Famille = a.FamilleCodif.Libelle,
                L3 = a.Codif3.Libelle, L4 = a.Codif4.Libelle, L5 = a.Codif5.Libelle, L6 = a.Codif6.Libelle,
                L7 = a.Codif7.Libelle, L8 = a.Codif8.Libelle, L9 = a.Codif9.Libelle, L10 = a.Codif10.Libelle,
            });

            var all = rows.ToList().ToDictionary(r => r.Code);
            Assert.Equal(5, all.Count);
            Assert.Equal(("Éclairage", ""), (all["ECL-001"].Groupe, all["ECL-001"].Famille ?? ""));
            Assert.Equal(("Éclairage", ""), (all["ÉCL-002"].Groupe, all["ÉCL-002"].Famille ?? ""));
            Assert.Equal(("Sonorisation", "Famille son"), (all["SON_01"].Groupe, all["SON_01"].Famille));
            Assert.Equal(("Sonorisation", ""), (all["son-02"].Groupe, all["son-02"].Famille ?? ""));
            Assert.All(all.Values, r => Assert.Equal("", string.Concat(r.L3, r.L4, r.L5, r.L6, r.L7, r.L8, r.L9, r.L10)));

            // What the grid adds: a count, a filter on a label, a first page sorted on one
            Assert.Equal(5, rows.Count());
            Assert.Equal(2, rows.Count(r => r.Groupe == "Sonorisation"));
            Assert.Equal(new[] { "ECL-001", "ECL-002", "ÉCL-002" }, Sorted(rows.Where(r => r.Groupe == "Éclairage").ToList().Select(r => r.Code)));
            Assert.Equal(new[] { "SON_01" }, rows.OrderByDescending(r => r.Famille).ThenBy(r => r.Code).Take(1).ToList().Select(r => r.Code));
        }

        [Fact]
        public void Association_BetweenColumnsOfDifferentWidths_Joins()
        {
            var currencies = Culprits.Provider().GetTable<LocClt>()
                .Select(c => new { c.IdTiers, Devise = c.DeviseCodif.Libelle })
                .ToList().ToDictionary(c => c.IdTiers, c => c.Devise ?? "");

            Assert.Equal(5, currencies.Count);
            Assert.Equal(("Euro", "", "Euro", "Dollar", "Euro"),
                (currencies["DUPONT"], currencies["DUP"], currencies["ÉLAN"], currencies["_USER_"], currencies["MARTIN"]));
        }
    }
}

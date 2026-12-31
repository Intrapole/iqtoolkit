using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Advantage.Data.Provider;
using IQToolkit.Data.Mapping;

namespace IQToolkit.Data.Advantage.Tests
{
    /// <summary>
    /// A small data set shaped like Locasyst's tables, where each row is there for a reason: an accent, a code that
    /// starts another, a blank where a value is expected, a '_', a number at the edge of its column. The tests on it
    /// (Locasyst*Tests) copy what Locasyst sends, with its mapping, its connection options and its table paths.
    /// A fault found at a customer's becomes a row here and a test.
    /// </summary>
    public static class Culprits
    {
        public const string Me = "BM";
        public const string Other = "ZZ";
        public const string NoBreakSpace = "\u00A0";
        public const string Recycled = "zzzzzzzzz";

        // Recognised by its name (AdvantageQueryProvider): the enum's value is the character stored
        public sealed class CharBackedAttribute : Attribute { }

        [CharBacked]
        public enum LocGenStatut : ushort
        {
            Devis = '1',
            Reservation = '2',
            Location = '3',
            NonDefini = ' '
        }

        // As PCSLib.Data's LocDetTypeLigne: values that differ by their case only, and one that is not ASCII
        [CharBacked]
        public enum TypeLigne : ushort
        {
            Accessoire = 'A',
            BlocTexteAvant = 'B',
            BlocTexteApres = 'b',
            VenteValorisee = 'Ð',
            NonDefini = ' '
        }

        [CharBacked]
        public enum Risque : ushort
        {
            Faible = '1',
            Fort = '3'
        }

        /// <summary>Codes of every kind in one table without a key, told apart by TYPE (LocCode).</summary>
        [Table(Name = "CulCode")]
        public class LocCode
        {
            [Column(DbType = "Char(10)", Name = "TYPE")]
            public string Type { get; set; }
            [Column(DbType = "Char(10)", Name = "CODIF")]
            public string Code { get; set; }
            [Column(DbType = "Char(30)", Name = "LIBELLE")]
            public string Libelle { get; set; }
            [Column(DbType = "Char(10)", Name = "COEF")]
            public string Coef { get; set; }
        }

        [Table(Name = "CulArt")]
        public class LocArt
        {
            [RecordNumber]
            public int RecordNumber { get; set; }
            [Column(DbType = "Char(15)", Name = "CODEART", IsPrimaryKey = true)]
            public string CodeArticle { get; set; }
            [Column(DbType = "Char(40)", Name = "DESIGN")]
            public string Designation { get; set; }
            [Column(DbType = "Char(10)", Name = "GROUPE")]
            public string Groupe { get; set; }
            [Column(DbType = "Char(10)", Name = "FAMILLE")]
            public string Famille { get; set; }
            [Column(DbType = "Binary", Name = "REFALIAS")]
            public bool EstAlias { get; set; }
            [Column(DbType = "Binary", Name = "REFOCCAZ")]
            public bool Occasion { get; set; }
            [Column(DbType = "Numeric(11,3)", Name = "PRXLOC")]
            public double TarifLocation1 { get; set; }
            [Column(DbType = "Numeric(4,0)", Name = "QTE")]
            public short Quantite { get; set; }
            [Column(DbType = "Numeric(8,4)", Name = "POIDS")]
            public double Poids { get; set; }
            [Column(DbType = "Numeric(2,0)", Name = "PREAVIS")]
            public sbyte Preavis { get; set; }
            [Column(DbType = "Numeric(12,0)", Name = "CUMUL")]
            public long Cumul { get; set; }
            [Column(DbType = "Numeric(6,0)", Name = "STOCK")]
            public int Stock { get; set; }
            [Column(DbType = "Text", Name = "OBS")]
            public string Observations { get; set; }
            [Column(DbType = "Date", Name = "DATECREAT")]
            public DateTime? DateCreation { get; set; }
            [Column(DbType = "Char(5)", Name = "HEURECREAT")]
            public string HeureCreation { get; set; }

            [CompositeField(DateMember = nameof(DateCreation), TimeMember = nameof(HeureCreation))]
            public DateTime? DTCreation
            {
                get { return DateAndHour(DateCreation, HeureCreation); }
                set { DateCreation = value?.Date; HeureCreation = value?.ToString("HH:mm"); }
            }

            [Association(KeyMembers = nameof(Groupe), RelatedKeyMembers = nameof(LocCode.Code))]
            [AssociationFilter(nameof(LocCode.Type), "GROUPE")]
            public LocCode GroupeCodif { get; set; }

            [Association(KeyMembers = nameof(Famille), RelatedKeyMembers = nameof(LocCode.Code))]
            [AssociationFilter(nameof(LocCode.Type), "FAMILLE")]
            public LocCode FamilleCodif { get; set; }

            // PCSLib.Data's LocArt has ten associations to LocCode, each on another TYPE
            [Association(KeyMembers = nameof(Groupe), RelatedKeyMembers = nameof(LocCode.Code))]
            [AssociationFilter(nameof(LocCode.Type), "TYPE3")]
            public LocCode Codif3 { get; set; }
            [Association(KeyMembers = nameof(Famille), RelatedKeyMembers = nameof(LocCode.Code))]
            [AssociationFilter(nameof(LocCode.Type), "TYPE4")]
            public LocCode Codif4 { get; set; }
            [Association(KeyMembers = nameof(Groupe), RelatedKeyMembers = nameof(LocCode.Code))]
            [AssociationFilter(nameof(LocCode.Type), "TYPE5")]
            public LocCode Codif5 { get; set; }
            [Association(KeyMembers = nameof(Famille), RelatedKeyMembers = nameof(LocCode.Code))]
            [AssociationFilter(nameof(LocCode.Type), "TYPE6")]
            public LocCode Codif6 { get; set; }
            [Association(KeyMembers = nameof(Groupe), RelatedKeyMembers = nameof(LocCode.Code))]
            [AssociationFilter(nameof(LocCode.Type), "TYPE7")]
            public LocCode Codif7 { get; set; }
            [Association(KeyMembers = nameof(Famille), RelatedKeyMembers = nameof(LocCode.Code))]
            [AssociationFilter(nameof(LocCode.Type), "TYPE8")]
            public LocCode Codif8 { get; set; }
            [Association(KeyMembers = nameof(Groupe), RelatedKeyMembers = nameof(LocCode.Code))]
            [AssociationFilter(nameof(LocCode.Type), "TYPE9")]
            public LocCode Codif9 { get; set; }
            [Association(KeyMembers = nameof(Famille), RelatedKeyMembers = nameof(LocCode.Code))]
            [AssociationFilter(nameof(LocCode.Type), "DEVISE")]
            public LocCode Codif10 { get; set; }
        }

        /// <summary>Dated prices: a two-column key, one of them a date (LocArtPx).</summary>
        [Table(Name = "CulArtPx")]
        public class LocArtPx
        {
            [Column(DbType = "Char(15)", Name = "CODEART", IsPrimaryKey = true)]
            public string CodeArticle { get; set; }
            [Column(DbType = "Date", Name = "DATETARIF", IsPrimaryKey = true)]
            public DateTime? DateDebut { get; set; }
            [Column(DbType = "Numeric(9,3)", Name = "PRXLOC")]
            public double TarifLocation1 { get; set; }
            [Column(DbType = "Numeric(9,3)", Name = "PRXLOC2")]
            public double TarifLocation2 { get; set; }
            [Column(DbType = "Numeric(9,3)", Name = "PRXLOC3")]
            public double TarifLocation3 { get; set; }
            [Column(DbType = "Numeric(9,3)", Name = "PRXLOC4")]
            public double TarifLocation4 { get; set; }
        }

        [Table(Name = "CulClt")]
        public class LocClt
        {
            [RecordNumber]
            public int RecordNumber { get; set; }
            [Column(DbType = "Char(10)", Name = "CODECLT", IsPrimaryKey = true)]
            public string IdTiers { get; set; }
            [Column(DbType = "Char(40)", Name = "NOM")]
            public string Nom { get; set; }
            [Column(DbType = "Char(10)", Name = "SUIVIPAR")]
            public string IdUtilisateurSuivi { get; set; }
            [Column(DbType = "Binary", Name = "FOURN")]
            public bool IsFournisseur { get; set; }
            [Column(DbType = "Char(1)", Name = "RISQUE")]
            public Risque? Risque { get; set; }
            [Column(DbType = "Char(3)", Name = "DEVISE")]
            public string Devise { get; set; }
            [Column(DbType = "Date", Name = "DATEMAJ")]
            public DateTime? DateModification { get; set; }
            [Column(DbType = "Char(5)", Name = "HEUREMAJ")]
            public string HEUREMAJ { get; set; }
            [Column(DbType = "Char(10)", Name = "INITMAJ")]
            public string IdUtilisateurModification { get; set; }

            [CompositeField(DateMember = nameof(DateModification), TimeMember = nameof(HEUREMAJ))]
            public DateTime? DTModification
            {
                get { return DateAndHour(DateModification, HEUREMAJ); }
                set { DateModification = value?.Date; HEUREMAJ = value?.ToString("HH:mm"); }
            }

            // A Char(3) joined to a Char(10), as LocClt.DEVISE to LocCode.CODIF
            [Association(KeyMembers = nameof(Devise), RelatedKeyMembers = nameof(LocCode.Code))]
            [AssociationFilter(nameof(LocCode.Type), "DEVISE")]
            public LocCode DeviseCodif { get; set; }
        }

        [Table(Name = "CulPer")]
        public class LocPer
        {
            [RecordNumber]
            public int RecordNumber { get; set; }
            [Column(DbType = "Char(10)", Name = "CODECLT", IsPrimaryKey = true)]
            public string IdTiers { get; set; }
            [Column(DbType = "Char(10)", Name = "CODEPER", IsPrimaryKey = true)]
            public string IdContact { get; set; }
            [Column(DbType = "Char(30)", Name = "NOM")]
            public string Nom { get; set; }
        }

        [Table(Name = "CulLoc")]
        public class LocGen
        {
            [Column(DbType = "Char(9)", Name = "NUMLOC", IsPrimaryKey = true)]
            public string NumeroLocation { get; set; }
            [Column(DbType = "Char(10)", Name = "CODECLT")]
            public string IdClient { get; set; }
            [Column(DbType = "Char(1)", Name = "STATUT")]
            public LocGenStatut? StatutLocation { get; set; }
            [Column(DbType = "Date", Name = "DATEDEP")]
            public DateTime? DateDepart { get; set; }
            [Column(DbType = "Char(5)", Name = "HEUREDEP")]
            public string HeureDepart { get; set; }
            [Column(DbType = "Numeric(11,2)", Name = "TOTALHT")]
            public double TotalHt { get; set; }
            [Column(DbType = "Char(10)", Name = "SUIVIPAR")]
            public string IdUtilisateurSuivi { get; set; }
            [Column(DbType = "Char(12)", Name = "DTVALID")]
            public string DTVALID { get; set; }
            [Column(DbType = "Text", Name = "NOTES")]
            public string Notes { get; set; }

            [CompositeField(DateMember = nameof(DateDepart), TimeMember = nameof(HeureDepart))]
            public DateTime? DTDepart
            {
                get { return DateAndHour(DateDepart, HeureDepart); }
                set { DateDepart = value?.Date; HeureDepart = value?.ToString("HH:mm"); }
            }

            [CharDateTimeField(Member = nameof(DTVALID), Format = "yyyyMMddHHmm")]
            public DateTime? DTValidation { get; set; }

            [Association(KeyMembers = nameof(IdClient), RelatedKeyMembers = nameof(LocClt.IdTiers))]
            public LocClt Client { get; set; }
        }

        /// <summary>No key: a row is told by its rental, date, hour and user (LocHist).</summary>
        [Table(Name = "CulHist")]
        public class LocHist
        {
            [Column(DbType = "Char(9)", Name = "NUMLOC")]
            public string NumeroLocation { get; set; }
            [Column(DbType = "Date", Name = "DATEMAJ")]
            public DateTime? DateModification { get; set; }
            [Column(DbType = "Char(5)", Name = "HEUREMAJ")]
            public string HEUREMAJ { get; set; }
            [Column(DbType = "Char(10)", Name = "INITMAJ")]
            public string IdUtilisateurModification { get; set; }
            [Column(DbType = "Binary", Name = "VU")]
            public bool VU { get; set; }
            [Column(DbType = "Text", Name = "DETAIL")]
            public string DETAIL { get; set; }
        }

        /// <summary>No key: a line is its rental and its right-aligned position (LocDet).</summary>
        [Table(Name = "CulDet")]
        public class LocDet
        {
            [Column(DbType = "Char(9)", Name = "NUMLOC")]
            public string NumeroLocation { get; set; }
            [Column(DbType = "Char(3)", Name = "LIGNE")]
            public string NumeroLigne { get; set; }
            [Column(DbType = "Char(1)", Name = "TYPELIG")]
            public TypeLigne? TypeLigne { get; set; }
            [Column(DbType = "Char(40)", Name = "DESIGN")]
            public string Designation { get; set; }
            [Column(DbType = "Numeric(7,2)", Name = "QTE")]
            public double Quantite { get; set; }
            [Column(DbType = "Numeric(11,3)", Name = "PU")]
            public double PrixUnitaire { get; set; }
            [Column(DbType = "Binary", Name = "ENOPTION")]
            public bool EnOption { get; set; }
            [Column(DbType = "Date", Name = "DATEDEP")]
            public DateTime? DateDepart { get; set; }
            [Column(DbType = "Text", Name = "TEXTE")]
            public string Texte { get; set; }
        }

        [Table(Name = "CulDev")]
        public class FacDev
        {
            [Column(DbType = "Char(9)", Name = "NUMDEV", IsPrimaryKey = true)]
            public string NUMDEV { get; set; }
            [Column(DbType = "Char(10)", Name = "CODECLT")]
            public string IdTiers { get; set; }
        }

        [Table(Name = "CulLiv")]
        public class FacLiv
        {
            [RecordNumber]
            public int RecordNumber { get; set; }
            [Column(DbType = "Char(9)", Name = "NUMDEV")]
            public string NUMDEV { get; set; }
            [Column(DbType = "Char(9)", Name = "NUMLIV")]
            public string NUMLIV { get; set; }
            [Column(DbType = "Char(1)", Name = "STATUT")]
            public string STATUT { get; set; }
            [Column(DbType = "Char(9)", Name = "NUMFAC")]
            public string NUMFAC { get; set; }
        }

        [Table(Name = "CulFac")]
        public class FacGen
        {
            [RecordNumber]
            public int RecordNumber { get; set; }
            [Column(DbType = "Char(9)", Name = "NUMFAC")]
            public string NumeroFacture { get; set; }
            [Column(DbType = "Char(10)", Name = "CODECLT")]
            public string IdTiers { get; set; }
            [Column(DbType = "Numeric(11,2)", Name = "TOTALHT")]
            public double TotalHt { get; set; }
        }

        [Table(Name = "CulSav")]
        public class LocSav
        {
            [RecordNumber]
            public int RecordNumber { get; set; }
            [Column(DbType = "Char(15)", Name = "CODEART")]
            public string CodeArticle { get; set; }
            [Column(DbType = "Char(9)", Name = "NUMFAC")]
            public string NUMFAC { get; set; }
            [Column(DbType = "Char(1)", Name = "STATUT")]
            public string STATUT { get; set; }
        }

        [Table(Name = "CulReg")]
        public class FacReg
        {
            [RecordNumber]
            public int RecordNumber { get; set; }
            [Column(DbType = "Char(10)", Name = "CODEREG")]
            public string CODEREG { get; set; }
            [Column(DbType = "Numeric(11,2)", Name = "MONTANT")]
            public double Montant { get; set; }
            [Column(DbType = "Date", Name = "DATEREG")]
            public DateTime? DateReglement { get; set; }
        }

        // As PCSLib.Data reads a date and its hour: an hour it cannot read is midnight
        private static DateTime? DateAndHour(DateTime? date, string hour)
        {
            if (!date.HasValue)
                return null;
            return Utils.TryParseTime(hour, out int h, out int m) ? date.Value.Date.AddHours(h).AddMinutes(m) : date.Value.Date;
        }

        private static readonly Dictionary<Type, string> Tables = new Dictionary<Type, string>
        {
            { typeof(LocCode), "CulCode" }, { typeof(LocArt), "CulArt" }, { typeof(LocArtPx), "CulArtPx" },
            { typeof(LocClt), "CulClt" }, { typeof(LocPer), "CulPer" }, { typeof(LocGen), "CulLoc" },
            { typeof(LocHist), "CulHist" }, { typeof(LocDet), "CulDet" }, { typeof(FacDev), "CulDev" },
            { typeof(FacLiv), "CulLiv" }, { typeof(FacGen), "CulFac" }, { typeof(LocSav), "CulSav" },
            { typeof(FacReg), "CulReg" },
        };

        private static bool IsLocalServer => string.Equals(TestSetup.ServerType, "Local", StringComparison.OrdinalIgnoreCase);

        /// <summary>The connection string PCSLib.Data's IQToolkitProvider writes.</summary>
        public static string ConnectionString =>
            $"Data Source={TestSetup.DataDir};ServerType={TestSetup.ServerType.ToLowerInvariant()};TableType=CDX;TrimTrailingSpaces=True;CharType=ANSI"
            + $";LockMode={(IsLocalServer ? "compatible" : "proprietary")}";

        /// <summary>The path of each table, as the desktop gives it from the X# data dictionary: folder and name, no extension.</summary>
        public static Dictionary<Type, string> TablePaths(Type elsewhere = null, string folder = null)
        {
            return Tables.ToDictionary(t => t.Key, t => Path.Combine(t.Key == elsewhere ? folder : TestSetup.DataDir, t.Value));
        }

        /// <summary>A provider made as Locasyst makes its own.</summary>
        public static AdvantageQueryProvider Provider(Dictionary<Type, string> tablePaths = null)
        {
            return new AdvantageQueryProvider(ConnectionString, tablePaths ?? TablePaths());
        }

        public static void Execute(string folder, params string[] statements)
        {
            using (var connection = new AdsConnection($"Data Source={folder};ServerType={TestSetup.ServerType};TableType=CDX;ShowDeleted=False;Pooling=False;"))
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

        public const string CreateCodes = "CREATE TABLE CulCode ([TYPE] Char(10), CODIF Char(10), LIBELLE Char(30), COEF Char(10))";

        /// <summary>Creates the tables in the test folder. Call after TestSetup.EnsureDatabase.</summary>
        public static void Create()
        {
            Execute(TestSetup.DataDir,
                CreateCodes,
                "INSERT INTO CulCode VALUES ('GROUPE', 'SON', 'Sonorisation', '1.5')",
                "INSERT INTO CulCode VALUES ('GROUPE', 'ECL', 'Éclairage', '2')",
                // The same code under another type: not a duplicate for the associations, one for a GROUP BY on CODIF
                "INSERT INTO CulCode VALUES ('FAMILLE', 'SON', 'Famille son', '')",
                "INSERT INTO CulCode VALUES ('DEVISE', 'EUR', 'Euro', '')",
                "INSERT INTO CulCode VALUES ('DEVISE', 'USD', 'Dollar', '')",
                "INSERT INTO CulCode VALUES ('UTIL', 'BM', 'Basile', 'x')",
                // A no-break space, which trimming removes on the client: only the server can test it
                $"INSERT INTO CulCode VALUES ('UTIL', 'ZZ', 'Sans droit', '{NoBreakSpace}')",

                "CREATE TABLE CulArt (CODEART Char(15), DESIGN Char(40), GROUPE Char(10), FAMILLE Char(10), REFALIAS Logical, REFOCCAZ Logical,"
                    + " PRXLOC Numeric(11,3), QTE Numeric(4,0), POIDS Numeric(8,4), PREAVIS Numeric(2,0), CUMUL Numeric(12,0), STOCK Numeric(6,0),"
                    + " OBS Memo, DATECREAT Date, HEURECREAT Char(5))",
                // Accents in a label, a memo of two lines
                "INSERT INTO CulArt VALUES ('ECL-001', 'Projecteur à découpe', 'ECL', '', FALSE, TRUE, 12.5, 3, 1.2345, 2, 12345678901, 100000, 'Ligne 1\r\nLigne 2 éà', '2026-03-15', '09:30')",
                // Zeros everywhere, no memo, a blank hour
                "INSERT INTO CulArt VALUES ('ECL-002', 'Projecteur PAR', 'ECL', '', FALSE, FALSE, 8, 0, 0, 0, 0, 0, NULL, '2026-03-15', '')",
                // The accent twin of ECL-002 (without an ADS server, = takes É for E); negative numbers; no date
                "INSERT INTO CulArt VALUES ('ÉCL-002', 'Jumeau accentué', 'ECL', '', TRUE, FALSE, 80, 1, -1.5, -1, -5, -100, '', NULL, NULL)",
                // '_' and '%' in texts; every number at the top of its column; midnight written 00:00
                "INSERT INTO CulArt VALUES ('SON_01', 'Enceinte 100% active', 'SON', 'SON', FALSE, TRUE, 99999.999, 9999, 999.9999, 99, 999999999999, 999999, 'x', '2025-12-31', '00:00')",
                // A code in lower case, quotes in a label
                "INSERT INTO CulArt VALUES ('son-02', 'L''enceinte d''angle', 'SON', '', TRUE, TRUE, 0.001, 12, 0.0001, 1, 1, 1, NULL, '2026-01-01', '23:59')",

                "CREATE TABLE CulArtPx (CODEART Char(15), DATETARIF Date, PRXLOC Numeric(9,3), PRXLOC2 Numeric(9,3), PRXLOC3 Numeric(9,3), PRXLOC4 Numeric(9,3))",
                "INSERT INTO CulArtPx VALUES ('ECL-001', '2025-01-01', 10, 11, 12, 13)",
                "INSERT INTO CulArtPx VALUES ('ECL-001', '2026-01-01', 12.5, 13.5, 14.5, 15.5)",
                // Not yet in force
                "INSERT INTO CulArtPx VALUES ('ECL-001', '2099-01-01', 99, 99, 99, 99)",
                // The accent twin's price: ECL-002 has none and must not get this one
                "INSERT INTO CulArtPx VALUES ('ÉCL-002', '2026-01-01', 80, 81, 82, 83)",
                "INSERT INTO CulArtPx VALUES ('SON_01', '2024-06-01', 5, 6, 7, 8)",

                "CREATE TABLE CulClt (CODECLT Char(10), NOM Char(40), SUIVIPAR Char(10), FOURN Logical, RISQUE Char(1), DEVISE Char(3), DATEMAJ Date, HEUREMAJ Char(5), INITMAJ Char(10))",
                "INSERT INTO CulClt VALUES ('DUPONT', 'Dupont & Fils', 'BM', FALSE, '1', 'EUR', '2026-05-01', '10:15', 'BM')",
                // A code that starts another one; a blank currency; a blank hour
                "INSERT INTO CulClt VALUES ('DUP', 'Dup court', 'BM', TRUE, '3', '', '2026-05-02', '', 'XX')",
                // Accents in the code and the name; no risk; never modified
                "INSERT INTO CulClt VALUES ('ÉLAN', 'Élan Événements', 'ZZ', FALSE, '', 'EUR', NULL, NULL, '')",
                // A code in underscores, as _USERMAIL_
                "INSERT INTO CulClt VALUES ('_USER_', 'Souligné', '', FALSE, '1', 'USD', '2026-05-03', '00:00', 'BM')",
                "INSERT INTO CulClt VALUES ('MARTIN', 'Martin SARL', 'ZZ', FALSE, '3', 'EUR', '2026-05-04', '23:59', 'ZZ')",

                "CREATE TABLE CulPer (CODECLT Char(10), CODEPER Char(10), NOM Char(30))",
                "INSERT INTO CulPer VALUES ('DUPONT', '1', 'Anne')",
                "INSERT INTO CulPer VALUES ('DUPONT', '2', 'Bob')",
                "INSERT INTO CulPer VALUES ('DUP', '1', 'Chloé')",
                "INSERT INTO CulPer VALUES ('MARTIN', '1', 'Dan')",
                // LocPer also holds each user's settings, under a client code that is not one
                "INSERT INTO CulPer VALUES ('UTIL', 'BM', 'Réglages')",
                "INSERT INTO CulPer VALUES (NULL, '9', 'Sans client')",

                "CREATE TABLE CulLoc (NUMLOC Char(9), CODECLT Char(10), STATUT Char(1), DATEDEP Date, HEUREDEP Char(5), TOTALHT Numeric(11,2), SUIVIPAR Char(10), DTVALID Char(12), NOTES Memo)",
                "INSERT INTO CulLoc VALUES ('226000001', 'DUPONT', '1', '2026-06-01', '08:00', 1500.5, 'BM', '202606010830', 'Livrer tôt')",
                "INSERT INTO CulLoc VALUES ('226000002', 'DUP', '2', '2026-06-02', '', 0, 'BM', '', NULL)",
                "INSERT INTO CulLoc VALUES ('226000003', 'ÉLAN', '3', '2026-06-03', '00:00', -20, 'ZZ', '', '')",
                "INSERT INTO CulLoc VALUES ('226000004', 'MARTIN', '3', '2026-06-03', '14:30', 99.99, 'ZZ', '', '')",
                // A client that no longer exists, no status, no date
                "INSERT INTO CulLoc VALUES ('226000005', 'GONE', '', NULL, NULL, 0, '', '', '')",
                "INSERT INTO CulLoc VALUES ('226000006', 'MARTIN', '1', '2026-06-04', '10:00', 10, 'BM', '', '')",

                "CREATE TABLE CulHist (NUMLOC Char(9), DATEMAJ Date, HEUREMAJ Char(5), INITMAJ Char(10), VU Logical, DETAIL Memo)",
                // Rental 1: its oldest row is someone else's and not seen
                "INSERT INTO CulHist VALUES ('226000001', '2026-06-01', '08:00', 'ZZ', FALSE, 'créé')",
                "INSERT INTO CulHist VALUES ('226000001', '2026-06-01', '09:00', 'BM', FALSE, 'modifié')",
                // Rental 2: its oldest row is mine; a later one by someone else does not count
                "INSERT INTO CulHist VALUES ('226000002', '2026-06-02', '10:00', 'BM', FALSE, '')",
                "INSERT INTO CulHist VALUES ('226000002', '2026-06-02', '11:00', 'ZZ', FALSE, '')",
                // Rental 3: seen
                "INSERT INTO CulHist VALUES ('226000003', '2026-06-03', '08:00', 'ZZ', TRUE, '')",
                // Rental 4: its oldest row has no user
                "INSERT INTO CulHist VALUES ('226000004', '2026-06-03', '09:00', '', FALSE, '')",
                "INSERT INTO CulHist VALUES ('226000004', '2026-06-03', '10:00', 'ZZ', FALSE, '')",
                // Rental 6: two rows the same day, the older one stored last
                "INSERT INTO CulHist VALUES ('226000006', '2026-06-04', '10:00', 'BM', FALSE, '')",
                "INSERT INTO CulHist VALUES ('226000006', '2026-06-04', '09:00', 'ZZ', FALSE, '')",

                "CREATE TABLE CulDet (NUMLOC Char(9), LIGNE Char(3), TYPELIG Char(1), DESIGN Char(40), QTE Numeric(7,2), PU Numeric(11,3), ENOPTION Logical, DATEDEP Date, TEXTE Memo)",
                "INSERT INTO CulDet VALUES ('226000001', '  1', 'A', 'Ligne une', 1, 10, FALSE, '2026-06-01', '')",
                // b and B are two types
                "INSERT INTO CulDet VALUES ('226000001', '  2', 'b', 'Bloc après', 0, 0, FALSE, NULL, 'texte')",
                "INSERT INTO CulDet VALUES ('226000001', '  3', 'B', 'Bloc avant', 2.5, 3.333, TRUE, NULL, NULL)",
                "INSERT INTO CulDet VALUES ('226000002', '  1', 'Ð', 'Vente valorisée', 1, 1, FALSE, NULL, NULL)",
                "INSERT INTO CulDet VALUES ('226000002', '  2', '', 'Sans type', 1, 1, FALSE, NULL, NULL)",
                // A deleted line, kept to be used again
                $"INSERT INTO CulDet VALUES ('{Recycled}', '', '', '', 0, 0, FALSE, NULL, NULL)",

                "CREATE TABLE CulDev (NUMDEV Char(9), CODECLT Char(10))",
                "INSERT INTO CulDev VALUES ('D1', 'DUPONT')",
                "INSERT INTO CulDev VALUES ('D2', 'DUP')",
                "INSERT INTO CulDev VALUES ('D3', 'MARTIN')",

                "CREATE TABLE CulLiv (NUMDEV Char(9), NUMLIV Char(9), STATUT Char(1), NUMFAC Char(9))",
                // Delivery numbers fill their column, as the real ones do: a shorter one comes padded inside a label
                "INSERT INTO CulLiv VALUES ('D1', 'L00000001', '2', '')",
                "INSERT INTO CulLiv VALUES ('D1', 'L00000002', '6', 'F0001')",
                // Old deliveries have no number
                "INSERT INTO CulLiv VALUES ('D2', '', '3', '')",
                "INSERT INTO CulLiv VALUES ('D2', '', '', '')",

                "CREATE TABLE CulFac (NUMFAC Char(9), CODECLT Char(10), TOTALHT Numeric(11,2))",
                "INSERT INTO CulFac VALUES ('F0001', 'DUPONT', 100)",
                "INSERT INTO CulFac VALUES ('F0002', 'ÉLAN', -50)",
                "INSERT INTO CulFac VALUES ('', 'MARTIN', 0)",

                "CREATE TABLE CulSav (CODEART Char(15), NUMFAC Char(9), STATUT Char(1))",
                "INSERT INTO CulSav VALUES ('ECL-001', 'F0001', '1')",
                "INSERT INTO CulSav VALUES ('SON_01', 'F0002', '2')",
                "INSERT INTO CulSav VALUES ('son-02', '', '3')",
                "INSERT INTO CulSav VALUES ('ECL-002', 'F9999', '1')",

                "CREATE TABLE CulReg (CODEREG Char(10), MONTANT Numeric(11,2), DATEREG Date)",
                "INSERT INTO CulReg VALUES ('12345678', 10, '2026-01-01')",
                // VO adds a 9th and 10th character: __ = moved to the history, _A = cancelled
                "INSERT INTO CulReg VALUES ('12345678__', 20, '2018-12-31')",
                "INSERT INTO CulReg VALUES ('12345678_A', 30, '2026-02-01')",
                // The same two characters one place earlier mean nothing
                "INSERT INTO CulReg VALUES ('1234567__X', 40, '2026-03-01')",
                "INSERT INTO CulReg VALUES ('', 0, NULL)",

                // Production tables all have indexes, and ADS reads through them when it can
                "CREATE INDEX CODECLT ON CulClt (CODECLT)",
                "CREATE INDEX NOM ON CulClt (NOM)",
                "CREATE INDEX CODEART ON CulArt (CODEART)",
                "CREATE INDEX ARTDATE ON CulArtPx (CODEART, DATETARIF)",
                "CREATE INDEX NUMLOC ON CulLoc (NUMLOC)",
                "CREATE INDEX CODECLT ON CulLoc (CODECLT)",
                "CREATE INDEX NUMLOC ON CulHist (NUMLOC)",
                "CREATE INDEX LOCLIG ON CulDet (NUMLOC, LIGNE)",
                "CREATE INDEX TYPECODE ON CulCode ([TYPE], CODIF)",
                "CREATE INDEX CLTPER ON CulPer (CODECLT, CODEPER)");
        }

        /// <summary>
        /// Adds what a customer's tables sometimes hold and should not: an id stored twice, an id left blank. Call after
        /// Create. Apart from the other rows, so that each test on clean data keeps its own numbers.
        /// </summary>
        public static void AddWrongData()
        {
            Execute(TestSetup.DataDir,
                // A client code given to two clients
                "INSERT INTO CulClt VALUES ('DUPONT', 'Dupont en double', 'ZZ', FALSE, '3', 'EUR', '2026-05-05', '12:00', 'ZZ')",
                // An article code stored twice, and an article without a code
                "INSERT INTO CulArt VALUES ('ECL-001', 'Projecteur en double', 'SON', '', FALSE, FALSE, 1, 1, 1, 1, 1, 1, NULL, NULL, NULL)",
                "INSERT INTO CulArt VALUES ('', 'Article sans code', 'ECL', '', FALSE, FALSE, 2, 2, 2, 2, 2, 2, NULL, NULL, NULL)",
                // The same contact of the same client, twice
                "INSERT INTO CulPer VALUES ('DUPONT', '1', 'Anne en double')",
                // A rental number given to two rentals
                "INSERT INTO CulLoc VALUES ('226000001', 'MARTIN', '2', '2026-07-01', '09:00', 1, 'ZZ', '', '')",
                // A code stored twice under its type, with two labels
                "INSERT INTO CulCode VALUES ('GROUPE', 'SON', 'Son en double', '')");
        }
    }
}

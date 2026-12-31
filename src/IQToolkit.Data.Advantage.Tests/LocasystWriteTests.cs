using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.RegularExpressions;
using Advantage.Data.Provider;
using IQToolkit.Data.Mapping;
using Xunit;
using static IQToolkit.Data.Advantage.Tests.Culprits;

namespace IQToolkit.Data.Advantage.Tests
{
    /// <summary>
    /// Writes copied from Locasyst (the client list's delete, the web services' rental changes, ConformiteApp's save),
    /// on the Culprits data set: transactions, rows found by several columns, values built from constants, locked rows.
    /// </summary>
    public class LocasystWriteTests
    {
        public LocasystWriteTests()
        {
            TestSetup.EnsureDatabase();
            Culprits.Create();
        }

        private static List<string> Sorted(IEnumerable<string> values) => values.OrderBy(v => v, StringComparer.Ordinal).ToList();

        // WebServices ExpansionHelpers.BuildPartialUpdateExpression: the new values as constants of each property's type
        private static Expression<Func<TEntity, object>> BuildPartialUpdateExpression<TEntity>(IEnumerable<(string propertyName, object value)> fields)
            where TEntity : new()
        {
            var parameter = Expression.Parameter(typeof(TEntity), "x");
            var bindings = new List<MemberBinding>();

            foreach (var (propertyName, value) in fields)
            {
                var entityProp = typeof(TEntity).GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance)
                    ?? throw new InvalidOperationException($"{typeof(TEntity).Name}.{propertyName} introuvable.");

                bindings.RemoveAll(b => b.Member.Name == propertyName);
                bindings.Add(Expression.Bind(entityProp, Expression.Constant(value, entityProp.PropertyType)));
            }

            var body = Expression.MemberInit(Expression.New(typeof(TEntity)), bindings);
            return Expression.Lambda<Func<TEntity, object>>(body, parameter);
        }

        // WebServices ColonnesTable.GetValeurVide
        private static object EmptyValue(Type type)
        {
            if (type == typeof(string))
                return string.Empty;
            if (Nullable.GetUnderlyingType(type) != null || !type.IsValueType)
                return null;
            return Activator.CreateInstance(type);
        }

        // PCSLib.Data AdsErrors.IsLockFailure
        private static bool IsLockFailure(Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException)
            {
                if (e is AdsException ads && (ads.Number == 5035 || (ads.Number == 7200 && Regex.IsMatch(ads.Message, @"NativeError\s*=\s*5035(?!\d)"))))
                    return true;
            }
            return false;
        }

        // XClientBrowser.DeleteClient: who deleted it is written first, then its contacts and the client go, in one
        // transaction. DUP starts DUPONT: nothing of DUPONT may go with it.
        [Fact]
        public void ClientDelete_StampsThenDeletes_InOneTransaction()
        {
            var provider = Culprits.Provider();
            var clients = provider.GetTable<LocClt>();
            var contacts = provider.GetTable<LocPer>();
            string codeClient = "DUP";
            int recordNumber = clients.Where(c => c.IdTiers == codeClient && c.IdTiers.StartsWith(codeClient)).Select(c => c.RecordNumber).ToList().Single();
            DateTime? deletedAt = new DateTime(2026, 12, 31, 17, 45, 0);
            var deletedBy = "~BM";
            int stamped = 0, contactsDeleted = 0, clientsDeleted = 0;

            provider.DoTransacted(() =>
            {
                stamped = clients.UpdatePartial(
                    clt => clt.RecordNumber == recordNumber && clt.IdTiers == codeClient && clt.IdTiers.StartsWith(codeClient),
                    clt => new LocClt { DTModification = deletedAt, IdUtilisateurModification = deletedBy });
                contactsDeleted = Updatable.Delete(contacts, per => per.IdTiers == codeClient && per.IdTiers.StartsWith(codeClient));
                clientsDeleted = Updatable.Delete(clients, clt => clt.RecordNumber == recordNumber && clt.IdTiers == codeClient && clt.IdTiers.StartsWith(codeClient));
            });

            Assert.Equal((1, 1, 1), (stamped, contactsDeleted, clientsDeleted));
            Assert.Equal(new[] { "DUPONT", "MARTIN", "_USER_", "ÉLAN" }, Sorted(clients.Select(c => c.IdTiers).ToList()));
            Assert.Equal(new[] { "Anne", "Bob", "Dan", "Réglages", "Sans client" }, Sorted(contacts.Select(p => p.Nom).ToList()));
        }

        // The web services refuse a change by throwing inside the transaction (ModificationRefusee): nothing stays written.
        // Local Server has no transactions (SAP: BeginTransaction, Commit and Rollback do nothing there): what was written
        // before the exception stays. The client list's delete runs there too.
        [Fact]
        public void Transaction_ThatThrows_LeavesNothingWritten_OnAServer()
        {
            var provider = Culprits.Provider();
            var rentals = provider.GetTable<LocGen>();
            var lines = provider.GetTable<LocDet>();

            var failure = Assert.ThrowsAny<Exception>(() => provider.DoTransacted(() =>
            {
                rentals.Insert(new LocGen { NumeroLocation = "226000099", IdClient = "DUPONT", StatutLocation = LocGenStatut.Devis });
                lines.UpdatePartial(d => d.NumeroLocation == "226000001" && d.NumeroLigne == "  1", d => new LocDet { Designation = "Changée" });
                throw new InvalidOperationException("refusé");
            }));

            Assert.Equal("refusé", failure.GetBaseException().Message);
            bool onAServer = !string.Equals(TestSetup.ServerType, "Local", StringComparison.OrdinalIgnoreCase);
            Assert.Equal(onAServer ? 6 : 7, rentals.Count());
            Assert.Equal(onAServer ? "Ligne une" : "Changée", lines.Where(d => d.NumeroLocation == "226000001" && d.NumeroLigne == "  1").ToList().Single().Designation);
        }

        // WebServices ModificationLocation: the header is written first, which locks it, then header and lines are read,
        // changed, and read again inside the same transaction for the answer
        [Fact]
        public void Transaction_ReadsWhatItWrote()
        {
            var provider = Culprits.Provider();
            var rentals = provider.GetTable<LocGen>();
            var lines = provider.GetTable<LocDet>();
            string numero = "226000001";
            List<LocDet> inside = null;
            LocGen header = null;

            provider.DoTransacted(() =>
            {
                Assert.Equal(1, rentals.UpdatePartial(l => l.NumeroLocation == numero, l => new LocGen { IdUtilisateurSuivi = "ZZ" }));
                header = rentals.Where(l => l.NumeroLocation == numero).Single();
                Assert.Equal(3, lines.Where(d => d.NumeroLocation == numero).ToList().Count);
                Assert.Equal(1, lines.UpdatePartial(d => d.NumeroLocation == numero && d.NumeroLigne == "  2", d => new LocDet { Quantite = 5 }));
                lines.Insert(new LocDet { NumeroLocation = numero, NumeroLigne = "  4", Designation = "Nouvelle", Quantite = 1 });
                inside = lines.Where(d => d.NumeroLocation == numero).ToList();
            });

            Assert.Equal("ZZ", header.IdUtilisateurSuivi);
            Assert.Equal(new[] { "  1|1", "  2|5", "  3|2.5", "  4|1" }, Sorted(inside.Select(d => FormattableString.Invariant($"{d.NumeroLigne}|{d.Quantite}"))));
            var after = lines.Where(d => d.NumeroLocation == numero).ToList();
            Assert.Equal(new[] { "  1|1", "  2|5", "  3|2.5", "  4|1" }, Sorted(after.Select(d => FormattableString.Invariant($"{d.NumeroLigne}|{d.Quantite}"))));
            Assert.Equal("ZZ", rentals.Where(l => l.NumeroLocation == numero).Single().IdUtilisateurSuivi);
        }

        // The web services read a row by its two-column key, change it and write it back whole (LocArtPx, LocPer, LocCltAd)
        [Fact]
        public void TwoColumnKey_WholeRow_IsUpdatedAndInserted()
        {
            var provider = Culprits.Provider();
            var prices = provider.GetTable<LocArtPx>();
            DateTime? date = new DateTime(2026, 1, 1);

            var price = prices.Where(p => p.CodeArticle == "ECL-001" && p.DateDebut == date).FirstOrDefault();
            price.TarifLocation1 = 20;
            price.TarifLocation4 = 0;
            Assert.Equal(1, prices.Update(price));
            Assert.Equal(1, prices.Insert(new LocArtPx { CodeArticle = "son-02", DateDebut = new DateTime(2026, 7, 1), TarifLocation1 = 3 }));

            var read = prices.ToList().Select(p => FormattableString.Invariant($"{p.CodeArticle}|{p.DateDebut:yyyy-MM-dd}|{p.TarifLocation1}|{p.TarifLocation4}"));
            Assert.Equal(new[]
            {
                "ECL-001|2025-01-01|10|13", "ECL-001|2026-01-01|20|0", "ECL-001|2099-01-01|99|99",
                "SON_01|2024-06-01|5|8", "son-02|2026-07-01|3|0", "ÉCL-002|2026-01-01|80|83",
            }, Sorted(read));

            var contacts = provider.GetTable<LocPer>();
            var contact = contacts.Where(p => p.IdTiers == "DUPONT" && p.IdContact == "2").FirstOrDefault();
            contact.Nom = "Robert";
            Assert.Equal(1, contacts.Update(contact));
            Assert.Equal(new[] { "Anne", "Chloé", "Dan", "Robert", "Réglages", "Sans client" }, Sorted(contacts.Select(p => p.Nom).ToList()));
        }

        // CommonController: a client is created or replaced by its code
        [Fact]
        public void InsertOrUpdate_ByATextKey()
        {
            var clients = Culprits.Provider().GetTable<LocClt>();

            clients.InsertOrUpdate(new LocClt { IdTiers = "NOUVEAU", Nom = "Nouveau client", IdUtilisateurSuivi = "BM" });
            clients.InsertOrUpdate(new LocClt { IdTiers = "DUPONT", Nom = "Dupont modifié", IdUtilisateurSuivi = "ZZ", Risque = Risque.Fort });

            Assert.Equal(6, clients.Count());
            var dupont = clients.Where(c => c.IdTiers == "DUPONT" && c.IdTiers.StartsWith("DUPONT")).ToList().Single();
            Assert.Equal(("Dupont modifié", "ZZ", Risque.Fort), (dupont.Nom, dupont.IdUtilisateurSuivi, dupont.Risque.Value));
            Assert.Equal("Nouveau client", clients.Where(c => c.IdTiers == "NOUVEAU").ToList().Single().Nom);
            Assert.Equal("Dup court", clients.Where(c => c.IdTiers == "DUP").ToList().Single().Nom);
        }

        // WebServices ModificationLocation: only the changed columns, their values given as constants
        [Fact]
        public void UpdatePartial_WithValuesBuiltFromConstants()
        {
            var provider = Culprits.Provider();
            var rentals = provider.GetTable<LocGen>();
            string numero = "226000002";

            Assert.Equal(1, rentals.UpdatePartial(l => l.NumeroLocation == numero, BuildPartialUpdateExpression<LocGen>(new (string, object)[]
            {
                (nameof(LocGen.IdClient), "MARTIN"),
                (nameof(LocGen.StatutLocation), LocGenStatut.Location),
                (nameof(LocGen.DateDepart), new DateTime(2026, 8, 1)),
                (nameof(LocGen.HeureDepart), null),
                (nameof(LocGen.TotalHt), 12.34),
                (nameof(LocGen.Notes), "Deux\r\nlignes"),
                (nameof(LocGen.IdUtilisateurSuivi), ""),
            })));

            var rental = rentals.Where(l => l.NumeroLocation == numero).Single();
            Assert.Equal(("MARTIN", LocGenStatut.Location, new DateTime(2026, 8, 1), "", 12.34, "Deux\r\nlignes", ""),
                (rental.IdClient, rental.StatutLocation.Value, rental.DateDepart.Value, rental.HeureDepart ?? "", rental.TotalHt, rental.Notes, rental.IdUtilisateurSuivi ?? ""));
            Assert.Equal(1500.5, rentals.Where(l => l.NumeroLocation == "226000001").Single().TotalHt);
        }

        // WebServices ModificationLocation.RecycleLigne: a deleted line keeps its record, every column emptied, under the
        // rental number of the recycled lines. LocDet has no key: the line is found by its rental and its position.
        [Fact]
        public void Line_IsEmptiedColumnByColumn()
        {
            var lines = Culprits.Provider().GetTable<LocDet>();
            string numeroLocation = "226000001", numeroLigne = "  2";
            var fields = typeof(LocDet).GetProperties()
                .Where(p => p.GetCustomAttribute<ColumnAttribute>() != null)
                .Select(p => (p.Name, EmptyValue(p.PropertyType)))
                .Append((nameof(LocDet.NumeroLocation), (object)Culprits.Recycled))
                .ToList();

            var changed = lines.UpdatePartial(
                d => d.NumeroLocation == numeroLocation && d.NumeroLigne == numeroLigne,
                BuildPartialUpdateExpression<LocDet>(fields));

            Assert.Equal(1, changed);
            Assert.Equal(new[] { "  1", "  3" }, Sorted(lines.Where(d => d.NumeroLocation == numeroLocation).Select(d => d.NumeroLigne).ToList()));
            var recycled = lines.Where(d => d.NumeroLocation == Culprits.Recycled).ToList();
            Assert.Equal(2, recycled.Count);
            Assert.All(recycled, d => Assert.Equal(("", "", 0d, 0d, false, null, ""),
                (d.NumeroLigne ?? "", d.Designation ?? "", d.Quantite, d.PrixUnitaire, d.EnOption, d.DateDepart, d.Texte ?? "")));
        }

        // WebServices ModificationLocation: LocHist has no key, a row is found by its rental, user, date and hour
        [Fact]
        public void HistoryRow_FoundByFourColumns_IsRewritten()
        {
            var history = Culprits.Provider().GetTable<LocHist>();
            string numeroLocation = "226000004", user = "ZZ", heureDerniere = "10:00";
            DateTime? dateDerniere = new DateTime(2026, 6, 3);
            DateTime? newDate = new DateTime(2026, 6, 5);

            var changed = history.UpdatePartial(
                h => h.NumeroLocation == numeroLocation && h.IdUtilisateurModification == user
                     && h.DateModification == dateDerniere && h.HEUREMAJ == heureDerniere,
                h => new LocHist { DateModification = newDate, HEUREMAJ = "11:30", DETAIL = "ligne 1\r\nligne 2", VU = true });

            Assert.Equal(1, changed);
            var rows = history.Where(h => h.NumeroLocation == numeroLocation).ToList()
                .Select(h => $"{h.DateModification:yyyy-MM-dd}|{h.HEUREMAJ}|{h.IdUtilisateurModification}|{h.VU}|{(h.DETAIL ?? "").Replace("\r\n", "/")}");
            Assert.Equal(new[] { "2026-06-03|09:00||False|", "2026-06-05|11:30|ZZ|True|ligne 1/ligne 2" }, Sorted(rows));
            Assert.Equal(9, history.Count());
        }

        // ConformiteApp TiersConformitePersistService: saved only if nobody changed the client since it was read. The new
        // values are constants under a conversion to object; the check is on date and hour, or on a date that may be empty.
        [Fact]
        public void Client_SavedOnlyIfUnchangedSinceItWasRead()
        {
            var clients = Culprits.Provider().GetTable<LocClt>();
            DateTime? savedAt = new DateTime(2026, 12, 31, 18, 0, 0);
            var parameter = Expression.Parameter(typeof(LocClt), "c");
            var set = Expression.Lambda<Func<LocClt, object>>(
                Expression.Convert(
                    Expression.MemberInit(Expression.New(typeof(LocClt)),
                        Expression.Bind(typeof(LocClt).GetProperty(nameof(LocClt.DTModification)), Expression.Constant(savedAt, typeof(DateTime?))),
                        Expression.Bind(typeof(LocClt).GetProperty(nameof(LocClt.Risque)), Expression.Constant(Risque.Fort, typeof(Risque?))),
                        Expression.Bind(typeof(LocClt).GetProperty(nameof(LocClt.IsFournisseur)), Expression.Constant(true)),
                        Expression.Bind(typeof(LocClt).GetProperty(nameof(LocClt.Nom)), Expression.Constant("Vérifié"))),
                    typeof(object)),
                parameter);

            string idTiers = "DUPONT";
            DateTime? stale = new DateTime(2026, 5, 1, 10, 14, 0);
            DateTime? expected = new DateTime(2026, 5, 1, 10, 15, 0);
            Assert.Equal(0, clients.UpdatePartial(c => c.IdTiers == idTiers && c.DTModification == stale, set));
            Assert.Equal(1, clients.UpdatePartial(c => c.IdTiers == idTiers && c.DTModification == expected, set));
            Assert.Equal(0, clients.UpdatePartial(c => c.IdTiers == idTiers && c.DTModification == expected, set));

            // Never modified: its date is empty
            string never = "ÉLAN";
            DateTime? expectedDate = null;
            Assert.Equal(1, clients.UpdatePartial(c => c.IdTiers == never && c.DateModification == expectedDate, set));

            var saved = clients.ToList().Where(c => c.Nom == "Vérifié").ToList();
            Assert.Equal(new[] { "DUPONT", "ÉLAN" }, Sorted(saved.Select(c => c.IdTiers)));
            Assert.All(saved, c => Assert.Equal((savedAt, Risque.Fort, true), (c.DTModification, c.Risque.Value, c.IsFournisseur)));
        }

        // A row another user holds: the failure must reach Locasyst as ADS's lock error (PCSLib.Data AdsErrors.IsLockFailure)
        [Fact]
        public void LockedRow_FailsWithTheLockError()
        {
            var clients = Culprits.Provider().GetTable<LocClt>();

            using (var other = new AdsConnection(Culprits.ConnectionString + ";Pooling=False"))
            {
                other.Open();
                using (var command = other.CreateCommand())
                {
                    command.CommandText = "SELECT * FROM CulClt WHERE CODECLT = 'MARTIN'";
                    using (var reader = command.ExecuteExtendedReader())
                    {
                        Assert.True(reader.Read());
                        reader.LockRecord();

                        var failure = Record.Exception(() => clients.UpdatePartial(c => c.IdTiers == "MARTIN", c => new LocClt { Nom = "Pris" }));

                        Assert.True(IsLockFailure(failure), failure?.ToString() ?? "no failure: the row was written");
                        reader.UnlockRecord();
                    }
                }
            }
            Assert.Equal("Martin SARL", clients.Where(c => c.IdTiers == "MARTIN").ToList().Single().Nom);
        }
    }
}

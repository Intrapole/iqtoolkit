using System;
using System.IO;
using System.Linq;
using Xunit;

namespace IQToolkit.Data.Advantage.Tests
{
    /// <summary>
    /// Writes whose predicate compares a text column with == and StartsWith together, their values in local variables:
    /// the shape of the desktop's client delete. Where ADS Local Server ranks É with E its = takes one for the other,
    /// LIKE does not: the two together match letter for letter.
    /// </summary>
    public class WriteByExactTextTests
    {
        public WriteByExactTextTests()
        {
            TestSetup.EnsureDatabase();
        }

        private static IEntityTable<TestEntity> TestTable(StringWriter sql)
        {
            var provider = new AdvantageQueryProvider($"Data Source={TestSetup.DataDir};ServerType={TestSetup.ServerType};TableType=CDX;ShowDeleted=False;Pooling=False;")
            {
                EnableOutboundCommandLogging = true,
                Log = sql
            };
            return provider.GetTable<TestEntity>("TestTable");
        }

        [Fact]
        public void Delete_ByEqualAndStartsWith_DeletesThatRow()
        {
            var sql = new StringWriter();
            var table = TestTable(sql);
            string name = "Alpha";
            int rowsBefore = table.Count();

            int deleted = Updatable.Delete(table, t => t.Name == name && t.Name.StartsWith(name));

            Assert.Equal(1, deleted);
            Assert.Equal(rowsBefore - 1, table.Count());
            Assert.Empty(table.Where(t => t.Id == 1));
            Assert.Contains(" LIKE ", sql.ToString());
        }

        [Fact]
        public void UpdatePartial_ByKeyEqualAndStartsWith_WritesTheLocalValues()
        {
            var sql = new StringWriter();
            var table = TestTable(sql);
            string name = "Alpha";
            string newName = "Omega";
            DateTime? stamp = new DateTime(2024, 5, 6, 7, 8, 0);

            int updated = table.UpdatePartial(
                t => t.Id == 1 && t.Name == name && t.Name.StartsWith(name),
                t => new TestEntity { Name = newName, CompositeDate = stamp });

            Assert.Equal(1, updated);
            var row = table.Single(t => t.Id == 1);
            Assert.Equal(newName, row.Name.Trim());
            Assert.Equal(stamp, row.CompositeDate);
            Assert.Contains(" LIKE ", sql.ToString());
        }

        [Fact]
        public void UpdatePartial_WhenStartsWithDoesNotMatch_WritesNothing()
        {
            var table = TestTable(new StringWriter());
            string name = "Alpha";
            string otherStart = "Alphx";

            int updated = table.UpdatePartial(
                t => t.Id == 1 && t.Name == name && t.Name.StartsWith(otherStart),
                t => new TestEntity { Name = "Omega" });

            Assert.Equal(0, updated);
            Assert.Equal(name, table.Single(t => t.Id == 1).Name.Trim());
        }
    }
}

using System;
using System.Linq;
using System.Linq.Expressions;
using Advantage.Data.Provider;
using IQToolkit.Data.Mapping;
using Xunit;
using Xunit.Abstractions;

namespace IQToolkit.Data.Advantage.Tests
{
    /// <summary>
    /// ADS 10 and 11 have no RECNO, VAL or LEN (nor DAY in 10). What they are sent instead is accepted by ADS 12 too, so
    /// these tests ask for it whatever the engine: run on ADS 12 they compare it with RECNO.
    /// The whole suite runs on an older engine with
    /// dotnet test -p:AdsClient=[folder of its ace32.dll, adsloc32.dll and axcws32.dll] -o [output folder of its own]
    /// </summary>
    public class OlderEngineTests
    {
        private const int RowCount = 4200;

        private readonly ITestOutputHelper _output;

        public OlderEngineTests(ITestOutputHelper output)
        {
            _output = output;
            TestSetup.EnsureDatabase();
            using (var connection = new AdsConnection($"Data Source={TestSetup.DataDir};ServerType={TestSetup.ServerType};TableType=CDX;ShowDeleted=False;Pooling=False;"))
            using (var command = connection.CreateCommand())
            {
                connection.Open();
                command.CommandText = "CREATE TABLE OldRows ([Number] Integer, Label Char(10), Amount Char(8), [Day] Date)";
                command.ExecuteNonQuery();
                for (int number = 1; number <= RowCount; number++)
                {
                    var label = number % 10 == 0 ? "" : "Row " + number % 7;
                    command.CommandText = $"INSERT INTO OldRows VALUES ({number}, '{label}', '{number % 100}.5', '2026-01-{number % 28 + 1:00}')";
                    command.ExecuteNonQuery();
                }
            }
        }

        [Table(Name = "OldRows")]
        public class OldRow
        {
            [RecordNumber]
            public int RecordNumber { get; set; }
            [Column(IsPrimaryKey = true)]
            public int Number { get; set; }
            [Column(DbType = "Char(10)")]
            public string Label { get; set; }
            [Column(DbType = "Char(8)")]
            public string Amount { get; set; }
            [Column(DbType = "Date")]
            public DateTime Day { get; set; }
        }

        private static AdvantageQueryProvider GetProvider(bool older = true)
        {
            var provider = AdvantageQueryProvider.Create($"Data Source={TestSetup.DataDir};ServerType={TestSetup.ServerType};TableType=CDX;ShowDeleted=False;TrimTrailingSpaces=True;");
            return older ? TestSetup.WithOlderSql(provider) : provider;
        }

        private static IQueryable<OldRow> Rows(AdvantageQueryProvider provider) => provider.GetTable<OldRow>("OldRows");

        private string Sql(IQueryable query)
        {
            var sql = ((AdvantageQueryProvider)query.Provider).GetQueryText(query.Expression);
            _output.WriteLine(sql);
            return sql;
        }

        // Past 64 and 4096 rows, each a further digit of ROWID
        [Fact]
        public void RecordNumber_ReadFromRowId_IsTheRecordNumber()
        {
            var rows = Rows(GetProvider());

            Assert.DoesNotContain("RECNO(t", Sql(rows));
            var all = rows.ToList();
            Assert.Equal(RowCount, all.Count);
            Assert.All(all, r => Assert.Equal(r.Number, r.RecordNumber));
            Assert.Equal(4097, rows.Single(r => r.RecordNumber == 4097).Number);
            Assert.Equal(new[] { 4200, 4199 }, rows.OrderByDescending(r => r.RecordNumber).Take(2).ToList().Select(r => r.Number).ToArray());
        }

        [Fact]
        public void RecordNumber_IsAskedOfTheEngine()
        {
            var rows = Rows(GetProvider(older: false));

            Assert.Equal(TestSetup.EngineVersion >= 12, Sql(rows).Contains("RECNO(t"));
            Assert.All(rows.Where(r => r.RecordNumber > 4000).ToList(), r => Assert.Equal(r.Number, r.RecordNumber));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Page_ReadByAChainOfRecordNumbers_IsOneIn(bool older)
        {
            var rows = Rows(GetProvider(older));
            var numbers = Enumerable.Range(0, 60).Select(i => 5 + i * 70).ToArray();

            var row = Expression.Parameter(typeof(OldRow), "r");
            var chain = numbers
                .Select(n => (Expression)Expression.Equal(Expression.Property(row, nameof(OldRow.RecordNumber)), Expression.Constant(n)))
                .Aggregate(Expression.OrElse);
            var page = rows.Where(Expression.Lambda<Func<OldRow, bool>>(chain, row));

            var sql = Sql(page);
            Assert.Contains(" IN (", sql);
            Assert.DoesNotContain(" OR ", sql);
            Assert.Equal(numbers, page.ToList().Select(r => r.Number).OrderBy(n => n).ToArray());
        }

        [Fact]
        public void Chain_WithAnotherCondition_StaysAnOr()
        {
            var rows = Rows(GetProvider()).Where(r => r.RecordNumber == 3 || r.RecordNumber == 5 || r.Number == 9);

            Assert.Contains(" OR ", Sql(rows));
            Assert.Equal(new[] { 3, 5, 9 }, rows.ToList().Select(r => r.Number).OrderBy(n => n).ToArray());
        }

        [Fact]
        public void Delete_ByRecordNumber_DeletesThatRow()
        {
            var provider = GetProvider();
            provider.GetTable<OldRow>("OldRows").Delete(r => r.RecordNumber == 4100);

            var left = Rows(provider).Where(r => r.Number >= 4099 && r.Number <= 4101).ToList().Select(r => r.Number).OrderBy(n => n).ToArray();
            Assert.Equal(new[] { 4099, 4101 }, left);
        }

        // LEN counted the padding of the CHAR: "Row 1" was 10 long, and a computed blank text was not empty
        [Fact]
        public void Length_LeavesThePaddingOut()
        {
            var rows = Rows(GetProvider());

            Assert.Equal(RowCount - RowCount / 10, rows.Count(r => r.Label.Length == 5));
            Assert.Equal(RowCount / 10, rows.Select(r => new { Text = r.Number > 0 ? r.Label : "" }).Count(r => string.IsNullOrEmpty(r.Text)));
        }

        [Fact]
        public void Day_And_NumberInAText_AreRead()
        {
            var rows = Rows(GetProvider());

            Assert.Equal(RowCount / 28, rows.Count(r => r.Day.Day == 28));
            Assert.Equal(RowCount / 100, rows.Count(r => Convert.ToDouble(r.Amount) == 99.5));
        }

        // ADS 11.10 refuses a parameter inside CASE, a function, a concatenation or a scalar subquery under AND or NOT
        [Fact]
        public void TextInsideAnotherExpression_IsALiteral()
        {
            var all = Rows(GetProvider());
            var rows = all.Where(r => r.Label != "");
            var six = "Row 6";

            var byLabel = rows.Where(r => (r.Label == six ? "Last" : r.Label.StartsWith("Row") ? "Other" : "?") == "Last");
            Assert.Contains("= 'Row 6'", Sql(byLabel));
            Assert.Contains("= :p", Sql(byLabel));
            Assert.Equal(rows.ToList().Count(r => r.Label == six), byLabel.Count());

            Assert.Equal(rows.ToList().Count(r => r.Label == six), rows.Count(r => r.Label.IndexOf("6") == 4));
            Assert.Equal(rows.ToList().Count(r => r.Label != six), rows.Count(r => !(("!" + r.Label) == "!Row 6")));
            Assert.Equal(rows.Count(), rows.Count(r => all.Where(o => o.Label == six).Max(o => o.Label) == six));
        }

        [Fact]
        public void TextComparedWithAColumn_StaysAParameter()
        {
            var rows = Rows(GetProvider());

            Assert.Contains("[Label] = :p0", Sql(rows.Where(r => r.Label == "Row 6")));
            Assert.Contains("LIKE :p0", Sql(rows.Where(r => r.Label.StartsWith("Row"))));
        }

        // A "late" label compares a date with today: the same refusal. Not a value with a time, which ADS cannot compare
        // with a date when it is a literal
        [Fact]
        public void DayInsideAnotherExpression_IsALiteral()
        {
            var rows = Rows(GetProvider()).Where(r => r.Label != "");
            var day = new DateTime(2026, 1, 15);
            var noon = day.AddHours(12);

            var late = rows.Where(r => (r.Day < day ? "Late" : "") == "Late");
            Assert.Contains("[Day] < {d '2026-01-15'}", Sql(late));
            Assert.Equal(rows.ToList().Count(r => r.Day < day), late.Count());
            Assert.Contains("[Day] < :p", Sql(rows.Where(r => r.Day < day)));
            Assert.Contains("[Day] < :p", Sql(rows.Where(r => (r.Day < noon ? "Late" : "") == "Late")));
        }

        // A quote cannot close the literal
        [Fact]
        public void QuoteInALiteral_IsDoubled()
        {
            var rows = Rows(GetProvider());

            Assert.Equal(0, rows.Count(r => (r.Label == "x' OR '1'='1" ? "Yes" : "No") == "Yes"));
            Assert.Equal(RowCount, rows.Count(r => (r.Label == "l'\u00e9t\u00e9" ? "Yes" : "No") == "No"));
        }
    }

    /// <summary>The same tests on the SQL of ADS 10 and 11, for a machine that has ADS 12 only.</summary>
    public class RecordNumberOlderSqlTests : RecordNumberTests
    {
        public RecordNumberOlderSqlTests(ITestOutputHelper output) : base(output)
        {
        }

        protected override AdvantageQueryProvider GetProvider() => TestSetup.WithOlderSql(base.GetProvider());
    }

    /// <inheritdoc cref="RecordNumberOlderSqlTests"/>
    public class FirstCopyLookupOlderSqlTests : FirstCopyLookupTests
    {
        protected override AdvantageQueryProvider GetProvider() => TestSetup.WithOlderSql(base.GetProvider());
    }
}

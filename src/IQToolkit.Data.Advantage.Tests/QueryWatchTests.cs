using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace IQToolkit.Data.Advantage.Tests
{
    /// <summary>
    /// <see cref="AdvantageQueryProvider.WatchQueries"/>: a list's export shows how far its query is, and its Annuler
    /// stops the query. ADS reports progress and stops a statement only while it prepares its rows; after the first row
    /// the provider counts the rows and stops the reading itself.
    /// </summary>
    public class QueryWatchTests
    {
        private readonly ITestOutputHelper _output;

        public QueryWatchTests(ITestOutputHelper output)
        {
            _output = output;
        }

        private static (AdvantageQueryProvider Provider, List<QueryFailedEventArgs> Failures) NewProvider()
        {
            TestSetup.EnsureDatabase();
            var provider = new AdvantageQueryProvider($"Data Source={TestSetup.DataDir};ServerType={TestSetup.ServerType};TableType=CDX;ShowDeleted=False;Pooling=False;");
            var failures = new List<QueryFailedEventArgs>();
            provider.QueryFailed += (s, e) => failures.Add(e);
            return (provider, failures);
        }

        private static string Seen(QueryWatch watch, List<int?> percents, string name)
        {
            percents.Add(watch.Percent);
            return name;
        }

        private static string CancelAt(QueryWatch watch, string name)
        {
            watch.Cancel();
            return name;
        }

        // About 13^6 rows to sort before the first one: ADS prepares them for about 30 seconds. Each joined on the one
        // before: IQToolkit writes CROSS JOIN for unrelated sources, which ADS SQL does not know, and merges joins with
        // the same condition.
        private static IQueryable<int> SlowQuery(AdvantageQueryProvider provider)
        {
            var codes = provider.GetTable<AssocCode>("AssocCodes");
            return (from a in codes
                    join b in codes on a.Type equals b.Type
                    join c in codes on b.Type equals c.Type
                    join d in codes on c.Type equals d.Type
                    join e in codes on d.Type equals e.Type
                    join f in codes on e.Type equals f.Type
                    orderby a.Id * 100000 + b.Id * 10000 + c.Id * 1000 + d.Id * 100 + e.Id * 10 + f.Id
                    select a.Id).Take(1);
        }

        private static async Task<int?> FirstReport(QueryWatch watch, Task running)
        {
            var waiting = Stopwatch.StartNew();
            while (!running.IsCompleted && waiting.Elapsed < TimeSpan.FromSeconds(30))
            {
                int? percent = watch.Percent;
                if (percent != null)
                {
                    return percent;
                }
                await Task.Delay(50);
            }
            return null;
        }

        [Fact]
        public void RowsRead_ArePercentOfTheTake()
        {
            var (provider, failures) = NewProvider();
            var percents = new List<int?>();

            using (var watch = provider.WatchQueries())
            {
                var names = provider.GetTable<Customer>("Customers")
                    .OrderBy(c => c.CustomerId)
                    .Take(4)
                    .Select(c => Seen(watch, percents, c.Name))
                    .ToList();

                Assert.Equal(3, names.Count);
                Assert.Equal(3, watch.RowsRead);
            }
            Assert.Equal(new int?[] { 25, 50, 75 }, percents);
            Assert.Empty(failures);
        }

        [Fact]
        public void Cancel_WhileReading_StopsAtTheNextRow_WithoutFailure()
        {
            var (provider, failures) = NewProvider();

            using (var watch = provider.WatchQueries())
            {
                var names = provider.GetTable<Customer>("Customers")
                    .OrderBy(c => c.CustomerId)
                    .Select(c => CancelAt(watch, c.Name));

                Assert.Throws<OperationCanceledException>(() => names.ToList());
                Assert.Equal(1, watch.RowsRead);
            }
            Assert.Empty(failures);
        }

        [Fact]
        public async Task Cancel_WhilePreparing_StopsTheStatement_WithoutFailure()
        {
            var (provider, failures) = NewProvider();

            using (var watch = provider.WatchQueries())
            {
                var started = Stopwatch.StartNew();
                var running = Task.Run(() => SlowQuery(provider).ToList());
                int? firstReport = await FirstReport(watch, running);
                var reported = started.Elapsed;
                var stopping = Stopwatch.StartNew();
                watch.Cancel();

                var thrown = await Assert.ThrowsAsync<OperationCanceledException>(() => running);
                var stopped = stopping.Elapsed;
                _output.WriteLine($"{TestSetup.ServerType}: first report {firstReport} % after {reported.TotalSeconds:F1} s, stopped {stopped.TotalSeconds:F1} s after Cancel");

                Assert.NotNull(firstReport);
                Assert.InRange(firstReport.Value, 1, 99);
                Assert.Equal("AdsException", thrown.InnerException?.GetType().Name);
                Assert.Equal(0, watch.RowsRead);
                Assert.True(stopped < TimeSpan.FromSeconds(5), $"stopped after {stopped}");
            }
            Assert.Empty(failures);
        }

        [Fact]
        public void AfterCancel_QueriesStopAtOnce_UntilTheWatchIsDisposed()
        {
            var (provider, failures) = NewProvider();
            var customers = provider.GetTable<Customer>("Customers");

            var watch = provider.WatchQueries();
            watch.Cancel();
            Assert.Throws<OperationCanceledException>(() => customers.ToList());
            watch.Dispose();

            Assert.Equal(3, customers.ToList().Count);
            Assert.Empty(failures);
        }
    }
}

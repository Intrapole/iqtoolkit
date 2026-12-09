using System.Collections.Generic;
using System.Linq;
using IQToolkit.Data.Mapping;
using Xunit;

namespace IQToolkit.Data.Advantage.Tests
{
    /// <summary>
    /// <see cref="AdvantageQueryProvider.QueryFailed"/>: an XBrowser reports its failed queries with it, because the grid's
    /// instant feedback source catches the exception. No Log here: Release builds run without one.
    /// </summary>
    public class QueryFailedEventTests
    {
        [Table(Name = "TestTable")]
        public class MissingColumnEntity
        {
            [Column(IsPrimaryKey = true)]
            public int Id { get; set; }

            [Column(Name = "NoSuchCol")]
            public string Missing { get; set; }
        }

        private static (AdvantageQueryProvider Provider, List<QueryFailedEventArgs> Failures) NewProvider()
        {
            TestSetup.EnsureDatabase();
            var provider = new AdvantageQueryProvider($"Data Source={TestSetup.DataDir};ServerType={TestSetup.ServerType};TableType=CDX;ShowDeleted=False;Pooling=False;");
            var failures = new List<QueryFailedEventArgs>();
            provider.QueryFailed += (s, e) => failures.Add(e);
            return (provider, failures);
        }

        [Fact]
        public void QueryFailed_AdsError_GivesTheSql()
        {
            var (provider, failures) = NewProvider();

            var thrown = Record.Exception(() => provider.GetTable<MissingColumnEntity>().Select(e => e.Missing).ToList());

            Assert.NotNull(thrown);
            var failure = Assert.Single(failures);
            Assert.Same(thrown, failure.Exception);
            Assert.Contains("NoSuchCol", failure.CommandText);
            Assert.Null(failure.Linq);
        }

        [Fact]
        public void QueryFailed_TranslationError_GivesTheLinq()
        {
            var (provider, failures) = NewProvider();

            var thrown = Record.Exception(() => provider.GetTable<TestEntity>().Where(t => t.Name.GetHashCode() == 1).ToList());

            Assert.NotNull(thrown);
            var failure = Assert.Single(failures);
            Assert.Same(thrown, failure.Exception);
            Assert.Null(failure.CommandText);
            Assert.Contains("GetHashCode", failure.Linq);
        }

        [Fact]
        public void QueryFailed_NotRaisedForAQueryThatWorks()
        {
            var (provider, failures) = NewProvider();

            _ = provider.GetTable<TestEntity>().Where(t => t.Id > 0).Take(1).ToList();

            Assert.Empty(failures);
        }
    }
}

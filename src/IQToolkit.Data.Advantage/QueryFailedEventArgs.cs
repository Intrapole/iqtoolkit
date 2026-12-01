using System;

namespace IQToolkit.Data.Advantage
{
    /// <summary>Data for <see cref="AdvantageQueryProvider.QueryFailed"/>.</summary>
    public sealed class QueryFailedEventArgs : EventArgs
    {
        public QueryFailedEventArgs(Exception exception, string commandText, string linq)
        {
            this.Exception = exception;
            this.CommandText = commandText;
            this.Linq = linq;
        }

        public Exception Exception { get; }

        /// <summary>The SQL sent to ADS, without its parameter values; null when the query failed in translation.</summary>
        public string CommandText { get; }

        /// <summary>The LINQ query, when it failed in translation (no SQL was written); null otherwise.</summary>
        public string Linq { get; }
    }
}

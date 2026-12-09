using System;
using System.Data.Common;
using System.Reflection;
using System.Threading;

namespace IQToolkit.Data.Advantage
{
    /// <summary>
    /// The queries a provider starts while someone waits for them (a list loading every row for its export): how far the
    /// last one is, and a way to stop them. Read and stopped from the waiting thread while the queries run on another.
    /// They run without the command timeout: the person waiting decides when to stop.
    /// From <see cref="AdvantageQueryProvider.WatchQueries"/>; once disposed, the queries that start are not watched.
    /// </summary>
    public sealed class QueryWatch : IDisposable
    {
        private static PropertyInfo _adsProgress;

        private readonly AdvantageQueryProvider _provider;
        private readonly object _gate = new object();
        private bool _cancelled;
        // ADS reports a statement's progress and checks for a stop only while it prepares its rows, before the first one
        private DbCommand _preparing;
        private bool _started;
        private int? _mostRows;
        private int _rowsRead;

        internal QueryWatch(AdvantageQueryProvider provider)
        {
            _provider = provider;
        }

        /// <summary>
        /// How far the last query started is, 0 to 100, or null while that is not known. Before its first row: the
        /// percentage ADS reports about every 2 seconds, not known until its first report. After: its rows read out of
        /// the Take at its root, not known without one.
        /// </summary>
        public int? Percent
        {
            get
            {
                lock (_gate)
                {
                    if (_preparing != null)
                    {
                        int prepared = AdsProgress(_preparing);
                        return prepared > 0 ? prepared : (int?)null;
                    }
                    if (_started && _mostRows > 0)
                    {
                        return (int)Math.Min(100, (long)this.RowsRead * 100 / _mostRows.Value);
                    }
                    return null;
                }
            }
        }

        /// <summary>The rows the last query started has returned so far.</summary>
        public int RowsRead => Volatile.Read(ref _rowsRead);

        /// <summary>Whether <see cref="Cancel"/> was called.</summary>
        public bool IsCancelled => Volatile.Read(ref _cancelled);

        /// <summary>
        /// Stops the queries of this watch with <see cref="OperationCanceledException"/>, which
        /// <see cref="AdvantageQueryProvider.QueryFailed"/> does not report: a query preparing its rows when ADS next
        /// reports its progress (within about 2 seconds), a query being read at its next row, a query starting at once.
        /// </summary>
        public void Cancel()
        {
            lock (_gate)
            {
                Volatile.Write(ref _cancelled, true);
                _preparing?.Cancel();
            }
        }

        public void Dispose()
        {
            _provider.StopWatching(this);
        }

        internal void Preparing(DbCommand command, int? mostRows)
        {
            lock (_gate)
            {
                this.ThrowIfCancelled();
                command.CommandTimeout = 0;
                _preparing = command;
                _started = true;
                _mostRows = mostRows;
                Volatile.Write(ref _rowsRead, 0);
            }
        }

        internal void Prepared()
        {
            lock (_gate)
            {
                _preparing = null;
            }
        }

        internal void RowRead()
        {
            this.ThrowIfCancelled();
            Interlocked.Increment(ref _rowsRead);
        }

        private void ThrowIfCancelled()
        {
            if (this.IsCancelled)
            {
                throw new OperationCanceledException("The query was stopped");
            }
        }

        // The ADS provider is not referenced at compile time
        private static int AdsProgress(DbCommand command)
        {
            var progress = _adsProgress ?? (_adsProgress = command.GetType().GetProperty("Progress"));
            return progress?.GetValue(command) is int percent ? percent : 0;
        }
    }
}

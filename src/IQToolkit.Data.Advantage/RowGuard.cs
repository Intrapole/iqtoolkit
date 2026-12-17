using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("IQToolkit.Data.Advantage.Tests")]

namespace IQToolkit.Data.Advantage
{
    /// <summary>
    /// A query returned rows it cannot hold: more than the Take at its root allows, or two rows with the same key.
    /// Thrown at the row that proves it, by a provider told to check (<see cref="AdvantageQueryProvider.GuardRows"/>).
    /// </summary>
    public class TooManyRowsException : InvalidOperationException
    {
        public TooManyRowsException(string reason, string row)
            : base(row == null ? reason : reason + ": " + row)
        {
            this.Reason = reason;
            this.Row = row;
        }

        /// <summary>What happened, without the row: the same text every time, to group the reports by.</summary>
        public string Reason { get; }

        /// <summary>The row that came once too often: its key when the rows have one, its position under a Take.</summary>
        public string Row { get; }
    }

    /// <summary>Counts the rows one command returns and stops it at the first row it cannot hold.</summary>
    internal sealed class RowCheck
    {
        internal const string OverTake = "The query returned more rows than its Take allows";
        internal const string SameKeyTwice = "The query returned two rows with the same key";

        private readonly int? _mostRows;
        private readonly Func<object, string> _readKey;
        private HashSet<string> _keysRead;
        private int _rowsRead;

        internal RowCheck(int? mostRows, Func<object, string> readKey)
        {
            _mostRows = mostRows;
            _readKey = readKey;
        }

        internal void Add(object row)
        {
            _rowsRead++;

            // A blank key is no key: rows without one are left to the code that lists them
            string key = _readKey != null && row != null ? _readKey(row) : null;
            if (key != null)
            {
                if (_keysRead == null)
                {
                    _keysRead = new HashSet<string>(StringComparer.Ordinal);
                }

                if (!_keysRead.Add(key))
                {
                    throw new TooManyRowsException(SameKeyTwice, key);
                }
            }

            if (_rowsRead > _mostRows)
            {
                string position = "row " + _rowsRead + " of Take(" + _mostRows + ")";
                throw new TooManyRowsException(OverTake, key == null ? position : position + ", key " + key);
            }
        }

        /// <summary>
        /// The most rows a query can return: the Take at its root, seen through the operators above it that keep or
        /// lower the row count. Null when nothing at the root says.
        /// </summary>
        internal static int? RootTake(Expression query)
        {
            while (query is MethodCallExpression call
                && (call.Method.DeclaringType == typeof(Queryable) || call.Method.DeclaringType == typeof(Enumerable))
                && call.Arguments.Count > 0)
            {
                switch (call.Method.Name)
                {
                    case "Take":
                        return call.Arguments.Count == 2
                            && PartialEvaluator.Eval(call.Arguments[1]) is ConstantExpression count
                            && count.Value is int rows
                            ? rows
                            : (int?)null;

                    case "Select":
                    case "Where":
                    case "OrderBy":
                    case "OrderByDescending":
                    case "ThenBy":
                    case "ThenByDescending":
                    case "Skip":
                    case "Distinct":
                    case "Cast":
                    case "AsQueryable":
                        query = call.Arguments[0];
                        break;

                    default:
                        return null;
                }
            }

            return null;
        }

        /// <summary>
        /// Reads a row's key as text: the values of <paramref name="keyMembers"/>, "/" between them, null when they
        /// are all blank.
        /// </summary>
        internal static Func<object, string> KeyReader(Type rowType, string[] keyMembers)
        {
            ParameterExpression row = Expression.Parameter(typeof(object), "row");
            Expression typedRow = Expression.Convert(row, rowType);
            IEnumerable<Expression> values = keyMembers.Select(member =>
                (Expression)Expression.Convert(Expression.PropertyOrField(typedRow, member.Trim()), typeof(object)));
            Func<object, object[]> readValues = Expression
                .Lambda<Func<object, object[]>>(Expression.NewArrayInit(typeof(object), values), row)
                .Compile();

            return r =>
            {
                object[] parts = readValues(r);
                if (parts.Length == 1)
                {
                    string single = Text(parts[0]);
                    return single.Length == 0 ? null : single;
                }

                string[] texts = Array.ConvertAll(parts, Text);
                return Array.TrueForAll(texts, t => t.Length == 0) ? null : string.Join("/", texts);
            };
        }

        // Only the blanks that fill the field: " SCENE" and "SCENE" are two codes
        private static string Text(object value)
        {
            return (Convert.ToString(value, CultureInfo.InvariantCulture) ?? "").TrimEnd();
        }
    }
}

using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using IQToolkit.Data.Common;

namespace IQToolkit.Data.Advantage
{
    public partial class AdvantageLanguage
    {
        partial class AdvantageLinguist
        {
            /// <summary>
            /// A page of a list sorted or filtered on a looked-up value (a correlated subquery: the client's name of a
            /// rental) reaches this point as <c>SELECT TOP 128 .. FROM (SELECT .., (SELECT ..) AS c0, (SELECT ..) AS c1
            /// FROM LocGen) ORDER BY c0, NUMLOC</c>: <see cref="RowExpressionSubqueryMerger"/> leaves it, as the sort needs
            /// c0. ADS then fills a temporary table with every row, every lookup computed (27 s for 207,000 rentals).
            /// This writes one SELECT, sorted on the column's name:
            /// <c>SELECT TOP 128 .., (SELECT ..) AS c0, (SELECT ..) AS c1 FROM LocGen ORDER BY c0, IFNULL(NUMLOC, NUMLOC)</c>.
            /// ADS computes c0 for every row and the rest for the 128 rows only (2.7 s).
            /// <para>
            /// The other sort columns go through IFNULL: next to a computed column, a plain selected one makes ADS compute
            /// the whole SELECT list of every row again. IFNULL keeps the order the temporary table gave; the column and
            /// <c>column + ''</c> sort some texts otherwise ("-- X").
            /// </para>
            /// <para>
            /// The rows must come in the order of the derived table: a grid takes its jumps from a query on the key alone,
            /// which has no lookup to spare and keeps that shape. So some sorts are left as they are (see
            /// <see cref="KeepsTheOrder"/>).
            /// </para>
            /// <para>
            /// A grid filtered on a lookup reads the rows of a page by their keys, with the filter again and no TOP: the
            /// derived table computed every lookup of every row for 50 rows (4.2 s). The single SELECT reads the 50.
            /// </para>
            /// </summary>
            class SortedLookupFlattener
            {
                // Pages only. A whole list computes every lookup whatever the shape, and the single SELECT was up to 30 %
                // slower there.
                private const int MostRows = 1000;

                private readonly QueryLanguage _language;
                private readonly SelectExpression _page;
                private readonly IReadOnlyList<OrderExpression> _sorts;
                private readonly SelectExpression _rows;
                private readonly HashSet<string> _lookups;

                private SortedLookupFlattener(QueryLanguage language, SelectExpression page, SelectExpression rows)
                {
                    _language = language;
                    _page = page;
                    _sorts = page.OrderBy ?? (IReadOnlyList<OrderExpression>)new OrderExpression[0];
                    _rows = rows;
                    _lookups = new HashSet<string>(rows.Columns.Where(c => SubqueryFinder.HasSubquery(c.Expression)).Select(c => c.Name));
                }

                // The query's own select only: below it, an ORDER BY without a TOP is refused and nothing is paged.
                public static Expression Flatten(QueryLanguage language, Expression expression)
                {
                    if (!(expression is ProjectionExpression projection) || !IsPlainSelect(projection.Select)
                        || !(IsPage(projection.Select) || IsUnsorted(projection.Select))
                        || !(projection.Select.From is SelectExpression rows) || !IsPlainSelect(rows) || !IsUnsorted(rows) || !(rows.From is TableExpression)
                        || AggregateFinder.HasAggregates(projection.Select) || AggregateFinder.HasAggregates(rows))
                        return expression;

                    var flattener = new SortedLookupFlattener(language, projection.Select, rows);
                    return flattener.ComputesFewerLookups() && flattener.KeepsTheOrder()
                        ? new ProjectionExpression(flattener.Flatten(), projection.Projector, projection.Aggregator)
                        : expression;
                }

                private static bool IsPlainSelect(SelectExpression select)
                {
                    return !select.IsDistinct && !select.IsReverse && (select.GroupBy == null || select.GroupBy.Count == 0);
                }

                private static bool IsPage(SelectExpression select)
                {
                    return select.Take is ConstantExpression take && take.Value is int count && count <= MostRows
                        && select.OrderBy != null && select.OrderBy.Count > 0;
                }

                private static bool IsUnsorted(SelectExpression select)
                {
                    return select.Take == null && select.Skip == null && (select.OrderBy == null || select.OrderBy.Count == 0);
                }

                // The WHERE repeats a lookup each time it names it (the find panel does several times), where the derived
                // table computes each one once.
                private bool ComputesFewerLookups()
                {
                    return this.LookupReferences(_page.Where) + _sorts.Sum(o => this.LookupReferences(o.Expression)) < _lookups.Count;
                }

                // Where ADS orders the derived table and the single SELECT differently:
                // - ascending and descending together: it puts the derived table's NULLs first in both directions;
                // - a numeric column: an empty DBF numeric is NULL in the derived table, before every value, but any
                //   expression on the column itself reads it as 0. A record number is never empty;
                // - a looked-up date: the MAX of empty DBF dates is not NULL and sorts after the rows that have no record to
                //   look up, where the derived table holds one blank for both. Numbers are left out with it.
                private bool KeepsTheOrder()
                {
                    return _sorts.All(o => o.OrderType == _sorts[0].OrderType)
                        && _sorts.All(o => this.LookupReferences(o.Expression) > 0
                            ? o.Expression.Type == typeof(string) || TypeHelper.GetNonNullableType(o.Expression.Type) == typeof(bool)
                            : AdvantageFormatter.IsRecordNumber(o.Expression) || !AdvantageFormatter.IsNumericColumn(o.Expression));
                }

                private int LookupReferences(Expression expression)
                {
                    return ColumnReferences.In(expression).Count(c => c.Alias == _rows.Alias && _lookups.Contains(c.Name));
                }

                private SelectExpression Flatten()
                {
                    var columns = _page.Columns.ToList();
                    var orderBy = _sorts
                        .Select(o => new OrderExpression(o.OrderType,
                            this.LookupReferences(o.Expression) > 0 ? this.SelectedName(columns, o.Expression) : Unselected(o.Expression)))
                        .ToList();

                    var page = new SelectExpression(_page.Alias, columns, _page.From, _page.Where, orderBy, null, false, _page.Skip, _page.Take, false);
                    var merged = SubqueryRemover.Remove(page, _rows);
                    return merged.SetWhere(_rows.Where == null ? merged.Where
                        : merged.Where == null ? _rows.Where
                        : _rows.Where.And(merged.Where));
                }

                // ADS refuses a subquery in ORDER BY, and a column's name inside an expression there (2121): the sorted
                // value is selected, and named. The function is how a bare name is written, as @@IDENTITY.
                private Expression SelectedName(List<ColumnDeclaration> columns, Expression sorted)
                {
                    var column = columns.FirstOrDefault(c => DbExpressionComparer.AreEqual(c.Expression, sorted));
                    if (column == null)
                    {
                        column = new ColumnDeclaration(columns.GetAvailableColumnName("sort"), sorted, _language.TypeSystem.GetColumnType(sorted.Type));
                        columns.Add(column);
                    }
                    return new FunctionExpression(sorted.Type, _language.Quote(column.Name), null);
                }

                private static Expression Unselected(Expression sorted)
                {
                    return sorted is ColumnExpression ? new FunctionExpression(sorted.Type, "IFNULL", new[] { sorted, sorted }) : sorted;
                }
            }

            class SubqueryFinder : DbExpressionVisitor
            {
                private bool _found;

                public static bool HasSubquery(Expression expression)
                {
                    var finder = new SubqueryFinder();
                    finder.Visit(expression);
                    return finder._found;
                }

                protected override Expression VisitSelect(SelectExpression select)
                {
                    _found = true;
                    return select;
                }
            }

            /// <summary>Every column reference, repeated ones and those inside subqueries included.</summary>
            class ColumnReferences : DbExpressionVisitor
            {
                private readonly List<ColumnExpression> _columns = new List<ColumnExpression>();

                public static IReadOnlyList<ColumnExpression> In(Expression expression)
                {
                    var references = new ColumnReferences();
                    references.Visit(expression);
                    return references._columns;
                }

                protected override Expression VisitColumn(ColumnExpression column)
                {
                    _columns.Add(column);
                    return column;
                }
            }
        }
    }
}

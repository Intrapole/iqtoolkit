using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using IQToolkit.Data.Common;
using IQToolkit.Data;

namespace IQToolkit.Data.Advantage
{
    public partial class AdvantageLanguage : QueryLanguage
    {
        private static readonly SqlTypeSystem typeSystem = new SqlTypeSystem();

        public AdvantageLanguage() { }

        /// <summary>
        /// Whether ADS 12 or later runs the SQL: RECNO and VAL are not in 10 and 11, which are still in use. Asked only
        /// when one of them is about to be written. LEN (not in 10 and 11) and DAY (not in 10) are never written, LENGTH
        /// and DAYOFMONTH being in all of them.
        /// </summary>
        internal Func<bool> IsAds12OrLater { get; set; } = () => true;

        public override QueryTypeSystem TypeSystem => typeSystem;

        public override string Quote(string name)
        {
            // Advantage uses [name] quoting like SQL Server
            if (name.StartsWith("[") && name.EndsWith("]"))
                return name;
            return "[" + name + "]";
        }

        public override Expression GetGeneratedIdExpression(MemberInfo member)
        {
            // Advantage SQL: SELECT @@IDENTITY
            return new FunctionExpression(TypeHelper.GetMemberType(member), "@@IDENTITY", null);
        }

        public override QueryLinguist CreateLinguist(QueryTranslator translator)
        {
            return new AdvantageLinguist(this, translator);
        }

        partial class AdvantageLinguist : QueryLinguist
        {
            public AdvantageLinguist(AdvantageLanguage language, QueryTranslator translator)
                : base(language, translator)
            {
            }

            public override Expression Translate(Expression expression)
            {
                // Composite field rewriting is handled by AdvantageMapper.Translate
                // so we don't need to do it here.
                
                // FIRST: Handle nullable .Value member access before any other transformations
                // This converts patterns like nullable.Value.Year => nullable.Year
                expression = NullableValueRemover.Remove(expression);
                
                // Optimize DISTINCT queries with navigation properties
                // When SingletonProjectionRewriter refuses to convert relationships to server-side joins
                // (because IsDistinct=true), we end up selecting all columns from parent tables.
                // This optimizer ensures only necessary columns are selected.
                expression = DistinctColumnOptimizer.Optimize(this.Language, expression);
                
                // NEW: Remove OrderBy from subqueries (Advantage/SQL Server limitation)
                // ORDER BY is invalid in subqueries unless TOP/SKIP is used.
                // We do this BEFORE RedundantSubqueryRemover so that subqueries with OrderBy can be merged.
                expression = OrderByRemover.Remove(expression);

                // Clean up after our rewriter
                expression = UnusedColumnRemover.Remove(expression);
                expression = RedundantColumnRemover.Remove(expression);
                expression = RedundantSubqueryRemover.Remove(expression);
                expression = RedundantJoinRemover.Remove(expression);

                // Fix for Advantage Error 7200: Unable to perform DISTINCT operation on this column: IMPORTARIF/OBS
                // This error occurs when a MEMO/BLOB column is included in a subquery that is part of a DISTINCT operation,
                // even if the column itself is not in the DISTINCT list.
                // We aggressively remove known problematic columns if they are not explicitly projected in the final result.
                // Note: UnusedColumnRemover should handle this, but sometimes fails to remove columns from the source table expression.
                expression = MemoColumnPruner.Prune(expression);

                // Proceed with normal translation (binding, optimization, etc.)
                expression = base.Translate(expression);

                // After the core merger, which leaves EXISTS / CASE projections in a derived table under the TOP.
                expression = RowExpressionSubqueryMerger.Merge(expression);
                return SortedLookupFlattener.Flatten(this.Language, expression);
            }

            public override string Format(Expression expression)
            {
                // Use the custom AdvantageFormatter to ensure positional parameters
                return AdvantageFormatter.Format(expression, this.Language);
            }

            public override Expression Parameterize(Expression expression)
            {
                expression = base.Parameterize(expression);
                // ADS 2123: empty DbParameter has no type. Keep '' as a SQL literal.
                expression = EmptyStringLiteralizer.Rewrite(expression);
                return NestedValueLiteralizer.Rewrite(expression);
            }

            /// <summary>
            /// Writes a text constant used inside another expression as a literal, and a day compared there with a date
            /// column; compared directly (<c>column = :p0</c>, <c>column LIKE :p0 + '%'</c>) they stay parameters.
            /// ADS refuses a parameter as a CASE result (NativeError 2159 "Parameter not allowed") and cannot ORDER BY
            /// a CASE whose result contains one (NativeError 2145), so sorting or filtering on a computed label
            /// (<c>x.A == "1" ? "Devis" : "Location"</c>) failed.
            /// ADS 11.10 also refuses one in a WHEN condition, a function, a concatenation or a scalar subquery once that
            /// condition is under AND or NOT (NativeError 2154 "The data type of a parameter cannot be determined");
            /// 10.10 and 12 accept it. CAST(:p0 AS ...) does not help. Same scope as <see cref="EmptyStringLiteralizer"/>.
            /// </summary>
            class NestedValueLiteralizer : DbExpressionVisitor
            {
                private int _depth;

                public static Expression Rewrite(Expression expression)
                {
                    return new NestedValueLiteralizer().Visit(expression);
                }

                protected override Expression VisitProjection(ProjectionExpression proj)
                {
                    var select = (SelectExpression)this.Visit(proj.Select);
                    return this.UpdateProjection(proj, select, proj.Projector, proj.Aggregator);
                }

                protected override Expression VisitClientJoin(ClientJoinExpression join)
                {
                    var projection = (ProjectionExpression)this.Visit(join.Projection);
                    return this.UpdateClientJoin(join, projection, join.OuterKey, join.InnerKey);
                }

                protected override Expression VisitConditional(ConditionalExpression c)
                {
                    return this.Nested(() => base.VisitConditional(c));
                }

                protected override Expression VisitScalar(ScalarExpression scalar)
                {
                    return this.Nested(() => base.VisitScalar(scalar));
                }

                protected override Expression VisitMethodCall(MethodCallExpression m)
                {
                    return IsLike(m) ? base.VisitMethodCall(m) : this.Nested(() => base.VisitMethodCall(m));
                }

                protected override Expression VisitBinary(BinaryExpression b)
                {
                    if (b.NodeType == ExpressionType.Add)
                        return this.Nested(() => base.VisitBinary(b));

                    var visited = base.VisitBinary(b);
                    if (_depth == 0 || !(visited is BinaryExpression test))
                        return visited;
                    var left = IsDateColumn(test.Right) ? DayLiteral(test.Left) : test.Left;
                    var right = IsDateColumn(test.Left) ? DayLiteral(test.Right) : test.Right;
                    return this.UpdateBinary(test, left, right, test.Conversion, test.IsLiftedToNull, test.Method);
                }

                protected override Expression VisitNamedValue(NamedValueExpression value)
                {
                    if (_depth > 0 && value.Value is ConstantExpression c && c.Value is string)
                        return c;
                    return value;
                }

                private static bool IsDateColumn(Expression e)
                {
                    return WithoutConvert(e) is ColumnExpression column
                        && column.QueryType is SqlQueryType type && type.SqlType == SqlType.Date;
                }

                // ADS compares a date column with a day only: a value with a time stays a parameter
                private static Expression DayLiteral(Expression e)
                {
                    return WithoutConvert(e) is NamedValueExpression value
                        && value.Value is ConstantExpression c && c.Value is DateTime day && day.TimeOfDay == TimeSpan.Zero
                        ? Expression.Constant(day, e.Type)
                        : e;
                }

                private static Expression WithoutConvert(Expression e)
                {
                    while (e.NodeType == ExpressionType.Convert)
                        e = ((UnaryExpression)e).Operand;
                    return e;
                }

                private static bool IsLike(MethodCallExpression m)
                {
                    return m.Method.DeclaringType == typeof(string)
                        && (m.Method.Name == "StartsWith" || m.Method.Name == "EndsWith" || m.Method.Name == "Contains");
                }

                private Expression Nested(Func<Expression> visit)
                {
                    _depth++;
                    try
                    {
                        return visit();
                    }
                    finally
                    {
                        _depth--;
                    }
                }
            }

            /// <summary>
            /// Core Parameterizer lifts every non-numeric constant, including <c>""</c>, into :pN.
            /// ADS cannot type an empty string parameter (native error 2123). Replace those
            /// NamedValues with a constant so the formatter emits <c>''</c> and no DbParameter is sent.
            /// Only the SQL select is rewritten — same scope as <see cref="Parameterizer"/> —
            /// so client-join projectors / outer keys keep their aliases for OuterParameterizer.
            /// </summary>
            class EmptyStringLiteralizer : DbExpressionVisitor
            {
                public static Expression Rewrite(Expression expression)
                {
                    return new EmptyStringLiteralizer().Visit(expression);
                }

                protected override Expression VisitProjection(ProjectionExpression proj)
                {
                    var select = (SelectExpression)this.Visit(proj.Select);
                    return this.UpdateProjection(proj, select, proj.Projector, proj.Aggregator);
                }

                protected override Expression VisitClientJoin(ClientJoinExpression join)
                {
                    var projection = (ProjectionExpression)this.Visit(join.Projection);
                    return this.UpdateClientJoin(join, projection, join.OuterKey, join.InnerKey);
                }

                protected override Expression VisitNamedValue(NamedValueExpression value)
                {
                    if (value.Value is ConstantExpression c && c.Value is string s && s.Length == 0)
                        return Expression.Constant(string.Empty);
                    return value;
                }
            }

            /// <summary>
            /// Removes .Value property access on Nullable types to allow SQL generator to handle nullable columns directly.
            /// Transforms: nullable.Value.Year => marker that formatter can understand
            /// This is necessary because SQL doesn't have a concept of .Value - you access properties directly on nullable columns.
            /// </summary>
            class NullableValueRemover : DbExpressionVisitor
            {
                public static Expression Remove(Expression expression)
                {
                    return new NullableValueRemover().Visit(expression);
                }

                protected override Expression VisitMemberAccess(MemberExpression m)
                {
                    // Handle pattern: nullable.Value.SomeMember
                    // For example: lg.DateCreation.Value.Year where DateCreation is DateTime?
                    if (m.Expression is MemberExpression inner &&
                        inner.Member.Name == "Value" &&
                        TypeHelper.IsNullableType(inner.Expression.Type))
                    {
                        // Get the underlying non-nullable type (e.g., DateTime from DateTime?)
                        var underlyingType = TypeHelper.GetNonNullableType(inner.Expression.Type);
                        
                        // Check if the member being accessed (e.g., Year) exists on the underlying type (DateTime)
                        if (m.Member.DeclaringType == underlyingType ||
                            (m.Member.DeclaringType != null && underlyingType.IsAssignableFrom(m.Member.DeclaringType)))
                        {
                            // Visit the nullable expression (e.g., lg.DateCreation)
                            var visitedNullable = this.Visit(inner.Expression);
                            
                            // Create a new MemberExpression with the nullable expression but keep the original member
                            // This will have a type mismatch, but the formatter will handle it specially
                            // We use the internal constructor via reflection to bypass validation
                            return CreateMemberAccess(visitedNullable, m.Member, m.Type);
                        }
                    }

                    return base.VisitMemberAccess(m);
                }

                private static Expression CreateMemberAccess(Expression expression, MemberInfo member, Type type)
                {
					var propertyInfo = (PropertyInfo)member;

					// If the expression type doesn't match the property's declaring type,
					// we need to convert (e.g., DateTime? -> DateTime)
					if (expression.Type != propertyInfo.DeclaringType &&
						TypeHelper.IsNullableType(expression.Type))
					{
						var underlyingType = TypeHelper.GetNonNullableType(expression.Type);
						if (underlyingType == propertyInfo.DeclaringType)
						{
							// Add a Convert node to cast DateTime? to DateTime
							// This is what the C# compiler does for nullable.Value
							expression = Expression.Convert(expression, underlyingType);
						}
					}

					return Expression.Property(expression, propertyInfo);
				}
            }

            class OrderByRemover : DbExpressionVisitor
            {
                public static Expression Remove(Expression expression)
                {
                    return new OrderByRemover().Visit(expression);
                }

                protected override Expression VisitSelect(SelectExpression select)
                {
                    // Visit children first
                    select = (SelectExpression)base.VisitSelect(select);

                    var from = RemoveFromSource(select.From);
                    if (from != select.From)
                    {
                        return new SelectExpression(
                            select.Alias,
                            select.Columns,
                            from,
                            select.Where,
                            select.OrderBy,
                            select.GroupBy,
                            select.IsDistinct,
                            select.Skip,
                            select.Take,
                            select.IsReverse
                        );
                    }

                    return select;
                }

                // A subquery can be the FROM itself or an operand of a join in the FROM: an association
                // (e.g. OrderBy(x => x.Client.Nom)) puts the ordered base query on the left of a LEFT OUTER JOIN,
                // and ADS rejects it there too (Error 7200, NativeError 2115).
                private static Expression RemoveFromSource(Expression source)
                {
                    if (source is SelectExpression subSelect)
                    {
                        // If subquery has OrderBy but no Take/Skip, the OrderBy is redundant and invalid in many SQL dialects
                        if (subSelect.OrderBy != null && subSelect.OrderBy.Count > 0 && subSelect.Take == null && subSelect.Skip == null)
                            return subSelect.SetOrderBy(null);
                        return subSelect;
                    }

                    if (source is JoinExpression join)
                    {
                        var left = RemoveFromSource(join.Left);
                        var right = RemoveFromSource(join.Right);
                        if (left != join.Left || right != join.Right)
                            return new JoinExpression(join.Join, left, right, join.Condition);
                    }

                    return source;
                }
            }

            /// <summary>
            /// ADS evaluates a derived table for every row before applying the TOP / START AT above it:
            /// <c>SELECT TOP 128 .. FROM (SELECT .., EXISTS(..) AS c0 FROM LocGen WHERE ..) ORDER BY NUMLOC</c> runs the
            /// EXISTS 40 000 times (≈ 280 ms), the same EXISTS in the TOP select runs it 128 times (≈ 3 ms).
            /// The core SubqueryMerger only merges derived tables whose columns are plain columns, so a projection with
            /// an EXISTS, a scalar subquery or a CASE stays nested. This merges that one case: a filtered table under a
            /// select, when the outer WHERE / ORDER BY do not use those computed columns (they would then be
            /// evaluated for every row whatever the shape).
            /// Sorting on a related column (<c>OrderBy(x => x.Client.Nom)</c>) puts the same derived table on the left
            /// of the association's LEFT OUTER JOIN under the TOP: merged there too, its WHERE moving above the joins.
            /// </summary>
            class RowExpressionSubqueryMerger : DbExpressionVisitor
            {
                public static Expression Merge(Expression expression)
                {
                    return new RowExpressionSubqueryMerger().Visit(expression);
                }

                protected override Expression VisitSelect(SelectExpression select)
                {
                    select = (SelectExpression)base.VisitSelect(select);

                    var from = FindMergeableSource(select.From);
                    if (from == null || !CanMerge(select, from))
                        return select;

                    var merged = SubqueryRemover.Remove(select, from);
                    var where = from.Where == null ? merged.Where
                        : merged.Where == null ? from.Where
                        : from.Where.And(merged.Where);
                    return merged.SetWhere(where);
                }

                // The derived table itself, or the leftmost operand of INNER / LEFT OUTER joins: filtering that operand
                // before or after those joins gives the same rows. Not under a RIGHT side or an APPLY.
                private static SelectExpression FindMergeableSource(Expression source)
                {
                    while (source is JoinExpression join)
                    {
                        if (join.Join != JoinType.InnerJoin && join.Join != JoinType.LeftOuter && join.Join != JoinType.SingletonLeftOuter)
                            return null;
                        source = join.Left;
                    }
                    return source as SelectExpression;
                }

                private static IEnumerable<Expression> JoinConditions(Expression source)
                {
                    while (source is JoinExpression join)
                    {
                        yield return join.Condition;
                        source = join.Left;
                    }
                }

                // Not only under a TOP: DevExpress server mode loads the visible rows with a keyed query
                // (WHERE NUMLOC = :k ...) that has none, and the derived table would still compute every row.
                private static bool CanMerge(SelectExpression select, SelectExpression from)
                {
                    if (select.IsDistinct || select.IsReverse || (select.GroupBy != null && select.GroupBy.Count > 0))
                        return false;

                    if (!(from.From is TableExpression))
                        return false;
                    if (from.IsDistinct || from.IsReverse || from.Take != null || from.Skip != null
                        || (from.OrderBy != null && from.OrderBy.Count > 0)
                        || (from.GroupBy != null && from.GroupBy.Count > 0))
                        return false;
                    if (AggregateFinder.HasAggregates(select) || AggregateFinder.HasAggregates(from))
                        return false;

                    var computed = new HashSet<string>(from.Columns
                        .Where(c => !(c.Expression is ColumnExpression) && c.Expression.NodeType != ExpressionType.Constant)
                        .Select(c => c.Name));
                    if (computed.Count == 0)
                        return false; // plain columns: the core merger's business

                    var usedOutsideColumns = new List<Expression> { select.Where };
                    if (select.OrderBy != null)
                        usedOutsideColumns.AddRange(select.OrderBy.Select(o => o.Expression));
                    usedOutsideColumns.AddRange(JoinConditions(select.From));
                    return !usedOutsideColumns
                        .Where(e => e != null)
                        .SelectMany(e => ReferencedColumnGatherer.Gather(e))
                        .Any(c => c.Alias == from.Alias && computed.Contains(c.Name));
                }
            }

            /// <summary>Aggregates in the select itself, not inside its subqueries (core AggregateChecker is internal).</summary>
            class AggregateFinder : DbExpressionVisitor
            {
                private bool found;

                public static bool HasAggregates(SelectExpression select)
                {
                    var finder = new AggregateFinder();
                    finder.Visit(select.Where);
                    finder.VisitOrderBy(select.OrderBy);
                    finder.VisitColumnDeclarations(select.Columns);
                    return finder.found;
                }

                protected override Expression VisitAggregate(AggregateExpression aggregate)
                {
                    this.found = true;
                    return aggregate;
                }

                protected override Expression VisitSubquery(SubqueryExpression subquery)
                {
                    return subquery;
                }

                protected override Expression VisitSelect(SelectExpression select)
                {
                    return select;
                }
            }

            class MemoColumnPruner : DbExpressionVisitor
            {
                public static Expression Prune(Expression expression)
                {
                    return new MemoColumnPruner().Visit(expression);
                }

                protected override Expression VisitSelect(SelectExpression select)
                {
                    select = (SelectExpression)base.VisitSelect(select);
                    
                    // Prune MEMO columns from DISTINCT projections
                    if (select.IsDistinct)
                    {
                        var newColumns = new List<ColumnDeclaration>();
                        bool changed = false;
                        
                        foreach (var col in select.Columns)
                        {
                            if (IsMemo(col.Expression))
                            {
                                changed = true;
                            }
                            else
                            {
                                newColumns.Add(col);
                            }
                        }
                        
                        if (changed)
                        {
                            select = new SelectExpression(
                                select.Alias, 
                                newColumns, 
                                select.From, 
                                select.Where, 
                                select.OrderBy, 
                                select.GroupBy, 
                                select.IsDistinct, 
                                select.Skip, 
                                select.Take, 
                                select.IsReverse
                            );
                        }
                    }

                    // Prune MEMO columns from GROUP BY clauses
                    // REMOVED: Pruning columns from GROUP BY changes the query semantics and leads to incorrect results (e.g. returning all rows if GroupBy becomes empty).
                    // If a Memo column is in GroupBy, let the database throw an error (e.g. 7200) rather than silently changing the query.
                    /*
                    if (select.GroupBy != null && select.GroupBy.Count > 0)
                    {
                        var newGroupBy = new List<Expression>();
                        bool changed = false;

                        foreach (var exp in select.GroupBy)
                        {
                            if (IsMemo(exp))
                            {
                                changed = true;
                            }
                            else
                            {
                                newGroupBy.Add(exp);
                            }
                        }

                        if (changed)
                        {
                            // If we removed columns from GroupBy, we must also remove them from the Select list
                            // to avoid "Column not found in GROUP BY clause" errors.
                            var newColumns = new List<ColumnDeclaration>();
                            foreach (var col in select.Columns)
                            {
                                if (IsMemo(col.Expression))
                                {
                                    // Skip Memo columns in Select list if we are pruning GroupBy
                                }
                                else
                                {
                                    newColumns.Add(col);
                                }
                            }

                            select = new SelectExpression(
                                select.Alias, 
                                newColumns, 
                                select.From, 
                                select.Where, 
                                select.OrderBy, 
                                newGroupBy, 
                                select.IsDistinct, 
                                select.Skip, 
                                select.Take, 
                                select.IsReverse
                            );
                        }
                    }
                    */
                    
                    return select;
                }

                private bool IsMemo(Expression exp)
                {
                    if (exp is ColumnExpression ce && ce.QueryType is SqlQueryType sqt)
                    {
                        if (sqt.SqlType == SqlType.Text || 
                            sqt.SqlType == SqlType.NText || 
                            sqt.SqlType == SqlType.Image ||
                            sqt.SqlType == SqlType.Binary)
                        {
                            return true;
                        }
                    }
                    return false;
                }
            }
        }
    }
}
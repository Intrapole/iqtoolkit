using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using IQToolkit.Data.Common;
using IQToolkit.Data.Mapping;

namespace IQToolkit.Data.Advantage
{
	/// <summary>
	/// Advantage-specific mapping that handles CompositeField and CharDateTimeField properties.
	/// Composite fields combine date and time columns into a single DateTime property.
	/// CharDateTimeField stores a DateTime as a single CHAR column with a configurable format.
	/// </summary>
	public class AdvantageMapping : AttributeMapping
	{
		/// <summary>
		/// <see cref="FunctionExpression"/> name written as <c>RECNO(alias)</c>. Its single argument is any column of the
		/// table: the record number has no column, the argument only carries the table alias through the rewrites.
		/// </summary>
		internal const string RecordNumberFunction = "RECNO";

		public AdvantageMapping(Type contextType = null)
			: base(contextType)
		{
		}

		/// <summary>
		/// Composite and CharDateTimeField virtual properties are NOT database columns.
		/// </summary>
		public override bool IsColumn(MappingEntity entity, MemberInfo member)
		{
			if (HasCompositeFieldAttribute(member))
				return false;

			if (HasCharDateTimeFieldAttribute(member))
				return false;

			return base.IsColumn(entity, member);
		}

		public override QueryMapper CreateMapper(QueryTranslator translator)
		{
			return new AdvantageMapper(this, translator);
		}

		private static bool HasCompositeFieldAttribute(MemberInfo member)
		{
			return member.GetCustomAttributes(typeof(CompositeFieldAttribute), true).Length > 0;
		}

		private static CompositeFieldAttribute GetCompositeFieldAttribute(MemberInfo member)
		{
			var attrs = member.GetCustomAttributes(typeof(CompositeFieldAttribute), true);
			return attrs.Length > 0 ? (CompositeFieldAttribute)attrs[0] : null;
		}

		private static bool HasCharDateTimeFieldAttribute(MemberInfo member)
		{
			return member.GetCustomAttributes(typeof(CharDateTimeFieldAttribute), true).Length > 0;
		}

		private static CharDateTimeFieldAttribute GetCharDateTimeFieldAttribute(MemberInfo member)
		{
			var attrs = member.GetCustomAttributes(typeof(CharDateTimeFieldAttribute), true);
			return attrs.Length > 0 ? (CharDateTimeFieldAttribute)attrs[0] : null;
		}

		/// <summary>
		/// Custom mapper that handles composite fields in WHERE clauses and SELECT projections.
		/// Also supports association filters from AdvantageEntityPolicy.
		/// </summary>
		private class AdvantageMapper : AdvancedMapper
		{
			private readonly AdvantageMapping _mapping;
			private AdvantageQueryProvider _provider;
			private static readonly MethodInfo StringTrimMethod =
				typeof(string).GetMethod(nameof(string.Trim), Type.EmptyTypes);
			private static readonly MethodInfo StringStartsWithMethod =
				typeof(string).GetMethod(nameof(string.StartsWith), new[] { typeof(string) });

			public AdvantageMapper(AdvantageMapping mapping, QueryTranslator translator)
				: base(mapping, translator)
			{
				_mapping = mapping;
			}

			public override Expression Translate(Expression expression)
			{
				// Runs the copies check of KeepFirstCopyPerKey
				var finder = new NavigationPropertyRewriter.ProviderFinder();
				finder.Find(expression);
				_provider = finder.Provider as AdvantageQueryProvider;

                // Step 0a: list.Contains(x) on a captured collection -> Enumerable.Contains, which QueryBinder turns into IN (...)
                expression = CollectionContainsRewriter.Rewrite(expression);

                // Step 0: Rewrite Select(nav).Distinct() to explicit Join/SelectMany
                // This avoids QueryBinder generating inefficient SQL (subquery with DISTINCT *)
                // which causes issues with Advantage (MEMO columns) and performance.
                expression = NavigationPropertyRewriter.Rewrite(_mapping, this.Translator.Police.Policy as AdvantageEntityPolicy, expression);

				// Step 1: Rewrite composite field comparisons (e.g., DTDEP > x) into date/time logic
				expression = AdvantageCompositeFieldRewriter.Rewrite(expression);
				// Step 1': Rewrite CharDateTimeField comparisons (e.g., DTMAJ > x) into string comparison logic
				expression = AdvantageCharDateTimeFieldRewriter.Rewrite(expression);
				
				// Step 1b: Expand composite/CharDateTime fields in SELECT projections BEFORE binding
				// This is critical: virtual fields must be replaced with their underlying columns
				// BEFORE QueryBinder creates the projection, otherwise the virtual field reference
				// gets baked into the query tree and SqlFormatter can't handle it.
				expression = CompositeFieldProjectionExpander.Expand(expression, _mapping);

				// Step 2: Normal translation (binding, optimization, etc.)
				expression = base.Translate(expression);

				// Step 2b: Rewrite composite / CharDateTime field comparisons AGAIN (e.g. inside Where clauses after ProjectTo)
				expression = AdvantageCompositeFieldRewriter.Rewrite(expression);
				expression = AdvantageCharDateTimeFieldRewriter.Rewrite(expression);

				// Step 2c: Convert MemberAccess on TableExpression/EntityExpression to ColumnExpression
				// This is needed because Step 2b introduces MemberAccess to underlying columns (Date/Time)
				// but SqlFormatter expects ColumnExpressions.
				expression = Columnizer.Columnize(expression, this);

				// Step 2c2: ORDER BY on composite fields must sort by underlying date/time columns
				expression = OrderByCompositeFieldRewriter.Rewrite(this, expression);
				expression = Columnizer.Columnize(expression, this);
				
				// Step 2d: Fix GROUP BY expressions that reference columns from projections with navigation properties
				// This ensures GROUP BY clauses correctly reference columns from joined tables
				expression = GroupByColumnFixer.Fix(expression);
				
				// Step 3: Expand composite field accesses in SELECT to underlying columns
				expression = CompositeFieldExpander.Expand(expression);
				expression = Columnizer.Columnize(expression, this);

				return expression;
			}

            class Columnizer : DbExpressionVisitor
            {
                private readonly AdvantageMapper mapper;

                private Columnizer(AdvantageMapper mapper)
                {
                    this.mapper = mapper;
                }

                public static Expression Columnize(Expression expression, AdvantageMapper mapper)
                {
                    return new Columnizer(mapper).Visit(expression);
                }

                protected override Expression VisitMemberAccess(MemberExpression m)
                {
                    var basicMapping = mapper.Mapping as BasicMapping;
                    if (basicMapping == null)
                        return base.VisitMemberAccess(m);

                // Check if accessing a member on a TableExpression
                if (m.Expression is TableExpression tex)
                {
                    // DON'T columnize virtual fields - let expanders handle them
                    if (HasCompositeFieldAttribute(m.Member) || HasCharDateTimeFieldAttribute(m.Member))
                    {
                        return base.VisitMemberAccess(m);
                    }
                    
                    if (basicMapping.IsColumn(tex.Entity, m.Member))
                    {
                        return new ColumnExpression(
                            TypeHelper.GetMemberType(m.Member),
                            mapper.GetColumnType(tex.Entity, m.Member),
                            tex.Alias,
                            basicMapping.GetColumnName(tex.Entity, m.Member)
                        );
                    }
                }
                // Check if accessing a member on an EntityExpression
                else if (m.Expression is EntityExpression ex)
                {
                     // DON'T columnize virtual fields - let expanders handle them
                     if (HasCompositeFieldAttribute(m.Member) || HasCharDateTimeFieldAttribute(m.Member))
                     {
                         return base.VisitMemberAccess(m);
                     }
                     
                     if (ex.Expression is AliasedExpression aex)
                     {
                         if (basicMapping.IsColumn(ex.Entity, m.Member))
                         {
                            return new ColumnExpression(
                                TypeHelper.GetMemberType(m.Member),
                                mapper.GetColumnType(ex.Entity, m.Member),
                                aex.Alias,
                                basicMapping.GetColumnName(ex.Entity, m.Member)
                            );
                         }
                     }
                     else
                     {
                         var memberExpr = FindMemberInEntity(ex.Expression, m.Member);
                         if (memberExpr != null)
                         {
                             return this.Visit(memberExpr);
                         }
                     }
                }
                // A composite field read after a projection (select new Dto { DT = e.DTDEP } then Where(d => d.DT ...)):
                // CompositeFieldProjectionExpander projects it through new E { DATEDEP = col, HEUREDEP = col }.DTDEP,
                // and AdvantageCompositeFieldRewriter compares that minimal entity's DATEDEP / HEUREDEP: their columns.
                else if (m.Expression is MemberInitExpression minit
                    && !HasCompositeFieldAttribute(m.Member) && !HasCharDateTimeFieldAttribute(m.Member)
                    && basicMapping.IsColumn(basicMapping.GetEntity(minit.Type), m.Member))
                {
                    var bound = FindMemberInEntity(minit, m.Member);
                    if (bound != null)
                        return this.Visit(bound);
                }

                return base.VisitMemberAccess(m);
                }

                private Expression FindMemberInEntity(Expression entityExpression, MemberInfo member)
                {
                    if (entityExpression is MemberInitExpression minit)
                    {
                        foreach (var binding in minit.Bindings.OfType<MemberAssignment>())
                        {
                            if (binding.Member.Name == member.Name)
                                return binding.Expression;
                        }
                        return FindMemberInEntity(minit.NewExpression, member);
                    }
                    else if (entityExpression is NewExpression nex && nex.Members != null)
                    {
                        for (int i = 0; i < nex.Members.Count; i++)
                        {
                            if (nex.Members[i].Name == member.Name)
                                return nex.Arguments[i];
                        }
                    }
                    
                    return null;
                }
            }

            class OrderByCompositeFieldRewriter : DbExpressionVisitor
            {
                private readonly AdvantageMapper mapper;
                private readonly AdvantageMapping mapping;

                private OrderByCompositeFieldRewriter(AdvantageMapper mapper)
                {
                    this.mapper = mapper;
                    this.mapping = mapper._mapping;
                }

                public static Expression Rewrite(AdvantageMapper mapper, Expression expression)
                {
                    return new OrderByCompositeFieldRewriter(mapper).Visit(expression);
                }

                protected override Expression VisitSelect(SelectExpression select)
                {
                    select = (SelectExpression)base.VisitSelect(select);

                    if (select.OrderBy == null || select.OrderBy.Count == 0)
                        return select;

                    var newOrderings = new List<OrderExpression>();
                    bool changed = false;

                    foreach (var order in select.OrderBy)
                    {
                        if (TryExpandCompositeOrderBy(order, out var expanded))
                        {
                            changed = true;
                            newOrderings.AddRange(expanded);
                        }
                        else
                        {
                            newOrderings.Add(order);
                        }
                    }

                    return changed ? select.SetOrderBy(newOrderings) : select;
                }

                private bool TryExpandCompositeOrderBy(OrderExpression order, out List<OrderExpression> orderings)
                {
                    orderings = null;

                    if (!(order.Expression is MemberExpression compositeAccess))
                        return false;

                    // Handle CharDateTimeField (single backing CHAR column)
                    var charAttr = GetCharDateTimeFieldAttribute(compositeAccess.Member);
                    if (charAttr != null)
                    {
                        if (!TryGetCharDateTimeColumnExpression(compositeAccess, charAttr, out var charExpr))
                            return false;

                        orderings = new List<OrderExpression>
                        {
                            new OrderExpression(order.OrderType, charExpr)
                        };
                        return true;
                    }

                    // Handle CompositeField (date + time backing columns)
                    var attr = GetCompositeFieldAttribute(compositeAccess.Member);
                    if (attr == null)
                        return false;

                    if (!TryGetUnderlyingColumnExpressions(compositeAccess, attr, out var dateExpr, out var timeExpr))
                        return false;

                    orderings = new List<OrderExpression>
                    {
                        new OrderExpression(order.OrderType, dateExpr),
                        new OrderExpression(order.OrderType, timeExpr)
                    };
                    return true;
                }

                private bool TryGetCharDateTimeColumnExpression(
                    MemberExpression virtualAccess,
                    CharDateTimeFieldAttribute attr,
                    out Expression charExpr)
                {
                    charExpr = null;

                    MappingEntity entity = null;
                    Expression entityBody = null;
                    TableAlias alias = null;

                    if (virtualAccess.Expression is EntityExpression entityExpression)
                    {
                        entity = entityExpression.Entity;
                        entityBody = entityExpression.Expression;
                        if (entityBody is AliasedExpression aliased)
                            alias = aliased.Alias;
                    }
                    else if (virtualAccess.Expression is TableExpression tableExpression)
                    {
                        entity = tableExpression.Entity;
                        alias = tableExpression.Alias;
                    }
                    else if (virtualAccess.Expression is MemberInitExpression projected)
                    {
                        // Sorted after a projection: the minimal entity CompositeFieldProjectionExpander projects it through
                        var projectedChar = (MemberInfo)projected.Type.GetProperty(attr.Member) ?? projected.Type.GetField(attr.Member);
                        charExpr = projectedChar == null ? null : ColumnizerFindMemberInEntity(projected, projectedChar);
                        return charExpr != null;
                    }
                    else
                    {
                        return false;
                    }

                    var charMember = (MemberInfo)entity.StaticType.GetProperty(attr.Member)
                                     ?? entity.StaticType.GetField(attr.Member);
                    if (charMember == null)
                        return false;

                    if (entityBody != null)
                        charExpr = ColumnizerFindMemberInEntity(entityBody, charMember);

                    if (charExpr == null && alias != null && mapping.IsColumn(entity, charMember))
                        charExpr = CreateColumnExpression(entity, charMember, alias);

                    return charExpr != null;
                }

                private bool TryGetUnderlyingColumnExpressions(
                    MemberExpression compositeAccess,
                    CompositeFieldAttribute attr,
                    out Expression dateExpr,
                    out Expression timeExpr)
                {
                    dateExpr = null;
                    timeExpr = null;

                    MappingEntity entity = null;
                    Expression entityBody = null;
                    TableAlias alias = null;

                    if (compositeAccess.Expression is EntityExpression entityExpression)
                    {
                        entity = entityExpression.Entity;
                        entityBody = entityExpression.Expression;
                        if (entityBody is AliasedExpression aliased)
                            alias = aliased.Alias;
                    }
                    else if (compositeAccess.Expression is TableExpression tableExpression)
                    {
                        entity = tableExpression.Entity;
                        alias = tableExpression.Alias;
                    }
                    else if (compositeAccess.Expression is MemberInitExpression projected)
                    {
                        // Sorted or grouped after a projection (the filter popup's OrderBy(g => g.Key)):
                        // the minimal entity CompositeFieldProjectionExpander projects it through
                        var projectedType = projected.Type;
                        var projectedDate = (MemberInfo)projectedType.GetProperty(attr.DateMember) ?? projectedType.GetField(attr.DateMember);
                        var projectedTime = (MemberInfo)projectedType.GetProperty(attr.TimeMember) ?? projectedType.GetField(attr.TimeMember);
                        dateExpr = projectedDate == null ? null : ColumnizerFindMemberInEntity(projected, projectedDate);
                        timeExpr = projectedTime == null ? null : ColumnizerFindMemberInEntity(projected, projectedTime);
                        return dateExpr != null && timeExpr != null;
                    }
                    else
                    {
                        return false;
                    }

                    var entityType = entity.StaticType;
                    var dateMember = (MemberInfo)entityType.GetProperty(attr.DateMember)
                                     ?? entityType.GetField(attr.DateMember);
                    var timeMember = (MemberInfo)entityType.GetProperty(attr.TimeMember)
                                     ?? entityType.GetField(attr.TimeMember);

                    if (dateMember == null || timeMember == null)
                        return false;

                    if (entityBody != null)
                    {
                        dateExpr = ColumnizerFindMemberInEntity(entityBody, dateMember);
                        timeExpr = ColumnizerFindMemberInEntity(entityBody, timeMember);
                    }

                    if (dateExpr == null && alias != null && mapping.IsColumn(entity, dateMember))
                    {
                        dateExpr = CreateColumnExpression(entity, dateMember, alias);
                    }

                    if (timeExpr == null && alias != null && mapping.IsColumn(entity, timeMember))
                    {
                        timeExpr = CreateColumnExpression(entity, timeMember, alias);
                    }

                    return dateExpr != null && timeExpr != null;
                }

                private ColumnExpression CreateColumnExpression(MappingEntity entity, MemberInfo member, TableAlias alias)
                {
                    return new ColumnExpression(
                        TypeHelper.GetMemberType(member),
                        mapper.GetColumnType(entity, member),
                        alias,
                        mapping.GetColumnName(entity, member));
                }

                private static Expression ColumnizerFindMemberInEntity(Expression entityExpression, MemberInfo member)
                {
                    if (entityExpression is MemberInitExpression minit)
                    {
                        foreach (var binding in minit.Bindings.OfType<MemberAssignment>())
                        {
                            if (binding.Member.Name == member.Name)
                                return binding.Expression;
                        }
                        return ColumnizerFindMemberInEntity(minit.NewExpression, member);
                    }

                    if (entityExpression is NewExpression nex && nex.Members != null)
                    {
                        for (int i = 0; i < nex.Members.Count; i++)
                        {
                            if (nex.Members[i].Name == member.Name)
                                return nex.Arguments[i];
                        }
                    }

                    return null;
                }
			}

			public override Expression GetMemberExpression(Expression root, MappingEntity entity, MemberInfo member)
			{
				// Check if this is an association relationship with a filter
				if (_mapping.IsAssociationRelationship(entity, member))
				{
					MappingEntity relatedEntity = _mapping.GetRelatedEntity(entity, member);
					ProjectionExpression projection = this.GetQueryExpression(relatedEntity);

					// Build WHERE clause for joining back to 'root'
					var declaredTypeMembers = _mapping.GetAssociationKeyMembers(entity, member).ToList();
					var associatedMembers = _mapping.GetAssociationRelatedKeyMembers(entity, member).ToList();

					Expression where = null;
					for (int i = 0, n = associatedMembers.Count; i < n; i++)
					{
						var parentKey = this.GetMemberExpression(root, entity, declaredTypeMembers[i]);
						var relatedKey = this.GetMemberExpression(projection.Projector, relatedEntity, associatedMembers[i]);
						Expression equal = relatedKey.Equal(parentKey);
						where = (where != null) ? where.And(equal) : equal;

						// ADS CHAR(n) pads with spaces, so a blank parent FK equals blank related keys
						// and a 1:1 LEFT JOIN multiplies the outer row (SingleOrDefault throws).
						// Guard only singleton associations whose parent key is still a column on the
						// outer table. Collections are client-joined: OuterParameterizer rewrites the
						// outer key to :n0, and TRIM(:n0) <> :p0 both filters valid rows and hits ADS 2123.
						// Not patched in BasicMapper/core — stay upstream-compatible; Advantage only.
						if (_mapping.IsSingletonRelationship(entity, member) && parentKey is ColumnExpression)
						{
							var nonEmpty = BuildStringKeyNonEmptyPredicate(parentKey);
							if (nonEmpty != null)
								where = where.And(nonEmpty).And(SameLetters(relatedKey, parentKey));
						}
					}

					// Becomes part of the JOIN ON condition
					where = this.AddAssociationFilters(where, member, relatedEntity, projection.Select.Alias);

					var related = projection.Select;
					if (_mapping.IsSingletonRelationship(entity, member))
						(related, where) = this.KeepFirstCopyPerKey(related, where, relatedEntity, associatedMembers, member);

					TableAlias newAlias = new TableAlias();
					var pc = ColumnProjector.ProjectColumns(
						this.Translator.Linguist.Language,
						projection.Projector,
						null,
						newAlias,
						projection.Select.Alias);

					LambdaExpression aggregator = Aggregator.GetAggregator(
						TypeHelper.GetMemberType(member),
						typeof(IEnumerable<>).MakeGenericType(pc.Projector.Type));

					var result = new ProjectionExpression(
						new SelectExpression(newAlias, pc.Columns, related, where),
						pc.Projector,
						aggregator
					);

					return this.Translator.Police.ApplyPolicy(result, member);
				}

				// Fall back to base implementation for non-associations or unfiltered associations
				return base.GetMemberExpression(root, entity, member);
			}

			/// <summary>
			/// ANDs to <paramref name="where"/> the association's filters on the related table under <paramref name="alias"/>:
			/// the <see cref="AdvantageEntityPolicy"/> one, then <see cref="AssociationFilterAttribute"/>.
			/// </summary>
			private Expression AddAssociationFilters(Expression where, MemberInfo member, MappingEntity relatedEntity, TableAlias alias)
			{
				var policy = this.Translator.Police.Policy as AdvantageEntityPolicy;
				var filter = policy?.GetAssociationFilter(member);
				if (filter != null)
				{
					var filterCondition = MemberToColumnRewriter.Rewrite(filter.Body, filter.Parameters[0], alias, relatedEntity, this);
					where = (where != null) ? where.And(filterCondition) : filterCondition;
				}

				var filterAttr = member.GetCustomAttributes(typeof(AssociationFilterAttribute), true)
					.Cast<AssociationFilterAttribute>()
					.FirstOrDefault();

				if (filterAttr != null && !string.IsNullOrWhiteSpace(filterAttr.Column) && !string.IsNullOrWhiteSpace(filterAttr.Value))
				{
					// relatedTable.Column = 'Value'
					var filterMember = relatedEntity.StaticType.GetProperty(filterAttr.Column) ??
						(MemberInfo)relatedEntity.StaticType.GetField(filterAttr.Column);

					if (filterMember != null && _mapping.IsColumn(relatedEntity, filterMember))
					{
						var columnExpr = this.CreateColumn(relatedEntity, filterMember, alias);
						var valueExpr = Expression.Constant(filterAttr.Value, TypeHelper.GetMemberType(filterMember));
						var filterCondition = Expression.Equal(columnExpr, valueExpr);
						where = (where != null) ? where.And(filterCondition) : filterCondition;
					}
				}

				return where;
			}

			// Longer than a DBF field name (10 characters), so it cannot hide a column of the table.
			private const string RecordNumberColumn = "RECORDNUMBER";

			/// <summary>
			/// Without enforced keys a table can hold several copies of a code (decades-old VO data does), and joining
			/// them all multiplies the parent row: a grid keyed on the parent then never finishes loading. VO reads a
			/// code through its index and lands on the copy with the lowest record number, so the join keeps that copy:
			/// <c>LEFT JOIN (SELECT ..., RECNO(t) AS RECORDNUMBER FROM T t) r ON r.RECORDNUMBER IN
			/// (SELECT MIN(RECNO(c)) FROM T c WHERE filter GROUP BY key) AND key = fk ...</c>
			/// Shaped for the core rewrites, which move the association's WHERE into the ON and re-project what it uses:
			/// a <c>WHERE RECNO(t) IN</c> on the related table would be merged there and RECNO(t) split from its table;
			/// the computed column keeps the derived table from being merged, and MIN is a function rather than an
			/// aggregate so the re-projection leaves it in its subquery. An INNER JOIN on the right of the LEFT JOIN
			/// instead would be read by ADS as filtering the whole row, bracketed or not.
			/// The GROUP BY runs over the related table on every query, so it is added only when the table holds
			/// copies, checked once per provider. ADS also builds the derived table whole before it joins, 0.3 to 0.7 s for
			/// 53,000 contacts: see <see cref="FirstCopyOfTheRow"/> for the queries that read few rows.
			/// </summary>
			private (SelectExpression Select, Expression Where) KeepFirstCopyPerKey(
				SelectExpression select, Expression where, MappingEntity relatedEntity, List<MemberInfo> keyMembers, MemberInfo association)
			{
				if (_provider == null || !(select.From is TableExpression table) || select.Where != null)
					return (select, where);

				var copies = new TableExpression(new TableAlias(), relatedEntity, table.Name);
				var copyKeys = keyMembers.Select(m => this.CreateColumn(relatedEntity, m, copies.Alias)).ToList();
				var copyFilter = this.AddAssociationFilters(null, association, relatedEntity, copies.Alias);

				if (!_provider.HoldsCopies(this.FindCopiesSql(copies, copyKeys, copyFilter)))
					return (select, where);

				if (_provider.FirstCopyPerRow)
					return this.FirstCopyOfTheRow(select, where, table, relatedEntity, keyMembers, copies, copyKeys, copyFilter);

				var intType = this.Translator.Linguist.Language.TypeSystem.GetColumnType(typeof(int));
				var firstCopies = new SelectExpression(
					new TableAlias(),
					new[] { new ColumnDeclaration(RecordNumberColumn, new FunctionExpression(typeof(int), "MIN", new Expression[] { RecordNumber(copyKeys[0]) }), intType) },
					copies, copyFilter, null, copyKeys);

				var tableKey = this.CreateColumn(relatedEntity, keyMembers[0], table.Alias);
				var withRecordNumber = select.SetColumns(select.Columns.Concat(new[] { new ColumnDeclaration(RecordNumberColumn, RecordNumber(tableKey), intType) }));
				var recordNumber = new ColumnExpression(typeof(int), intType, select.Alias, RecordNumberColumn);
				return (withRecordNumber, where.And(new InExpression(recordNumber, firstCopies)));
			}

			/// <summary>
			/// <see cref="AdvantageQueryProvider.FirstCopyPerRow"/>: the table joined as it is, its index used, and the first
			/// copy looked for through the index too:
			/// <c>LEFT JOIN T r ON RECNO(r) IN (SELECT MIN(RECNO(c)) FROM T c WHERE c.key = r.key AND filter) AND key = fk ...</c>
			/// The record number is the column of <see cref="RecordNumberAttribute"/>, which the core rewrites carry from
			/// the derived table to the table like any other.
			/// </summary>
			private (SelectExpression Select, Expression Where) FirstCopyOfTheRow(
				SelectExpression select, Expression where, TableExpression table, MappingEntity relatedEntity, List<MemberInfo> keyMembers,
				TableExpression copies, List<ColumnExpression> copyKeys, Expression copyFilter)
			{
				var intType = this.Translator.Linguist.Language.TypeSystem.GetColumnType(typeof(int));
				const string recordNumber = RecordNumberAttribute.ColumnName;

				Expression sameCode = copyFilter;
				for (int i = 0; i < keyMembers.Count; i++)
				{
					var key = this.CreateColumn(relatedEntity, keyMembers[i], select.Alias);
					Expression same = copyKeys[i].Equal(key);
					if (key.Type == typeof(string))
						same = same.And(SameLetters(copyKeys[i], key));
					sameCode = (sameCode != null) ? sameCode.And(same) : same;
				}

				var firstCopy = new SelectExpression(
					new TableAlias(),
					new[] { new ColumnDeclaration(RecordNumberColumn, new FunctionExpression(typeof(int), "MIN", new Expression[] { RecordNumber(copyKeys[0]) }), intType) },
					copies, sameCode);

				if (!select.Columns.Any(c => c.Name == recordNumber))
					select = select.AddColumn(new ColumnDeclaration(recordNumber, new ColumnExpression(typeof(int), intType, table.Alias, recordNumber), intType));

				return (select, where.And(new InExpression(new ColumnExpression(typeof(int), intType, select.Alias, recordNumber), firstCopy)));
			}

			/// <summary>
			/// <c>SELECT TOP 1 n FROM (SELECT COUNT(*) AS n FROM T WHERE filter AND key not blank GROUP BY key) WHERE n &gt; 1</c>.
			/// Blank codes are left out: the join never matches them (<see cref="BuildStringKeyNonEmptyPredicate"/>).
			/// </summary>
			private string FindCopiesSql(TableExpression table, List<ColumnExpression> keys, Expression filter)
			{
				var where = filter;
				foreach (var key in keys)
				{
					var nonEmpty = BuildStringKeyNonEmptyPredicate(key);
					if (nonEmpty != null)
						where = (where != null) ? where.And(nonEmpty) : nonEmpty;
				}

				var language = this.Translator.Linguist.Language;
				var intType = language.TypeSystem.GetColumnType(typeof(int));
				var counts = new SelectExpression(
					new TableAlias(),
					new[] { new ColumnDeclaration("n", new AggregateExpression(typeof(int), "Count", null, false), intType) },
					table, where, null, keys);
				var count = new ColumnExpression(typeof(int), intType, counts.Alias, "n");
				var copies = new SelectExpression(
					new TableAlias(),
					new[] { new ColumnDeclaration("n", count, intType) },
					counts, Expression.GreaterThan(count, Expression.Constant(1)), null, null, false, null, Expression.Constant(1), false);

				return AdvantageFormatter.Format(copies, language);
			}

			private ColumnExpression CreateColumn(MappingEntity entity, MemberInfo member, TableAlias alias)
			{
				return new ColumnExpression(
					TypeHelper.GetMemberType(member),
					this.GetColumnType(entity, member),
					alias,
					_mapping.GetColumnName(entity, member));
			}

			private static FunctionExpression RecordNumber(ColumnExpression anyColumnOfTheTable)
			{
				return new FunctionExpression(typeof(int), RecordNumberFunction, new Expression[] { anyColumnOfTheTable });
			}

			/// <summary>
			/// Predicate for JOIN ON: parent string key is not null and not blank after TRIM.
			/// ADS CHAR(n) stores '' as spaces; TRIM(col) &lt;&gt; '' is what actually rejects them.
			/// <c>string.IsNullOrEmpty</c> formats as <c>col = ''</c>, which still matches spaces.
			/// Composite keys: each string part is guarded, so any blank part fails the join.
			/// </summary>
			private static Expression BuildStringKeyNonEmptyPredicate(Expression parentKey)
			{
				if (parentKey == null || parentKey.Type != typeof(string) || StringTrimMethod == null)
					return null;

				var notNull = parentKey.NotEqual(Expression.Constant(null, typeof(string)));
				var trimmed = Expression.Call(parentKey, StringTrimMethod);
				var notBlank = trimmed.NotEqual(Expression.Constant(string.Empty));
				return notNull.And(notBlank);
			}

			/// <summary>
			/// <c>relatedKey LIKE RTRIM(parentKey) + '%'</c>, next to their =. Where ADS Local Server ranks É with E (a site
			/// without an ADS server) its = takes GRÈS for GRES, and the join returned the parent once for each; LIKE
			/// compares letter for letter. RTRIM and not TRIM: a code can begin with a blank.
			/// </summary>
			private static Expression SameLetters(Expression relatedKey, Expression parentKey)
			{
				return Expression.Call(relatedKey, StringStartsWithMethod,
					new FunctionExpression(typeof(string), "RTRIM", new[] { parentKey }));
			}

			/// <summary>
			/// Rewrites member access expressions in a filter lambda to column expressions with the correct table alias.
			/// </summary>
			private class MemberToColumnRewriter : DbExpressionVisitor
			{
				private readonly ParameterExpression parameter;
				private readonly TableAlias alias;
				private readonly MappingEntity entity;
				private readonly AdvantageMapper mapper;

				private MemberToColumnRewriter(
					ParameterExpression parameter,
					TableAlias alias,
					MappingEntity entity,
					AdvantageMapper mapper)
				{
					this.parameter = parameter;
					this.alias = alias;
					this.entity = entity;
					this.mapper = mapper;
				}

				public static Expression Rewrite(
					Expression expression,
					ParameterExpression parameter,
					TableAlias alias,
					MappingEntity entity,
					AdvantageMapper mapper)
				{
					return new MemberToColumnRewriter(parameter, alias, entity, mapper).Visit(expression);
				}

				protected override Expression VisitMemberAccess(MemberExpression m)
				{
					// Convert member access on filter parameter to ColumnExpression
					if (m.Expression == this.parameter)
					{
						if (this.mapper._mapping.IsColumn(this.entity, m.Member))
						{
							var columnName = this.mapper._mapping.GetColumnName(this.entity, m.Member);
							var columnType = this.mapper.GetColumnType(this.entity, m.Member);
							return new ColumnExpression(
								TypeHelper.GetMemberType(m.Member),
								columnType,
								this.alias,
								columnName);
						}
					}
					return base.VisitMemberAccess(m);
				}
			}

			/// <summary>
			/// Build entity expression with underlying date/time columns (not composite fields).
			/// </summary>
			public override EntityExpression GetEntityExpression(Expression root, MappingEntity entity)
			{
				var assignments = new List<EntityAssignment>();

				foreach (MemberInfo mi in _mapping.GetMappedMembers(entity))
				{
					if (_mapping.IsAssociationRelationship(entity, mi))
						continue;

				// For composite fields, include their underlying date/time columns instead
				if (HasCompositeFieldAttribute(mi))
				{
					var attr = GetCompositeFieldAttribute(mi);
					var dateMember = entity.StaticType.GetProperty(attr.DateMember) ?? (MemberInfo)entity.StaticType.GetField(attr.DateMember);
					var timeMember = entity.StaticType.GetProperty(attr.TimeMember) ?? (MemberInfo)entity.StaticType.GetField(attr.TimeMember);
					
					if (!assignments.Any(a => a.Member == dateMember))
					{
						var dateExpr = base.GetMemberExpression(root, entity, dateMember);
						if (dateExpr != null)
							assignments.Add(new EntityAssignment(dateMember, dateExpr));
					}
					
					if (!assignments.Any(a => a.Member == timeMember))
					{
						var timeExpr = base.GetMemberExpression(root, entity, timeMember);
						if (timeExpr != null)
							assignments.Add(new EntityAssignment(timeMember, timeExpr));
					}
					
					continue;
				}

				// For CharDateTimeField, include the single backing CHAR column instead
				if (HasCharDateTimeFieldAttribute(mi))
				{
					var charAttr = GetCharDateTimeFieldAttribute(mi);
					var charMember = entity.StaticType.GetProperty(charAttr.Member) ?? (MemberInfo)entity.StaticType.GetField(charAttr.Member);

					if (charMember != null && !assignments.Any(a => a.Member == charMember))
					{
						var charExpr = base.GetMemberExpression(root, entity, charMember);
						if (charExpr != null)
							assignments.Add(new EntityAssignment(charMember, charExpr));
					}

					continue;
				}

					var me = base.GetMemberExpression(root, entity, mi);
					if (me != null)
						assignments.Add(new EntityAssignment(mi, me));
				}

				return new EntityExpression(entity, this.BuildEntityExpression(entity, assignments));
			}

			/// <summary>
			/// A captured <c>List&lt;T&gt;</c> / <c>HashSet&lt;T&gt;</c> compiles <c>codes.Contains(x)</c> to an instance call,
			/// which QueryBinder does not translate ("The method 'Contains' is not supported").
			/// <c>Enumerable.Contains(constant, x)</c> is the form it binds to <c>x IN (...)</c> (and to <c>0 &lt;&gt; 0</c> when empty).
			/// Runs after the partial evaluator, so a captured collection is already a constant.
			/// </summary>
			private class CollectionContainsRewriter : ExpressionVisitor
			{
				public static Expression Rewrite(Expression expression)
				{
					return new CollectionContainsRewriter().Visit(expression);
				}

				protected override Expression VisitMethodCall(MethodCallExpression m)
				{
					var visited = base.VisitMethodCall(m);
					if (visited is MethodCallExpression call
						&& call.Method.Name == nameof(Enumerable.Contains)
						&& call.Arguments.Count == 1
						&& call.Object is ConstantExpression collection
						&& collection.Value != null
						&& !(collection.Value is string)
						&& !(collection.Value is IQueryable))
					{
						var elementType = call.Arguments[0].Type;
						var enumerableType = typeof(IEnumerable<>).MakeGenericType(elementType);
						if (enumerableType.IsAssignableFrom(collection.Type))
						{
							return Expression.Call(
								typeof(Enumerable),
								nameof(Enumerable.Contains),
								new[] { elementType },
								Expression.Constant(collection.Value, enumerableType),
								call.Arguments[0]);
						}
					}
					return visited;
				}
			}

			private class NavigationPropertyRewriter : ExpressionVisitor
			{
				private readonly AdvantageMapping mapping;
				private readonly AdvantageEntityPolicy policy;
				private IQueryProvider provider;

				private NavigationPropertyRewriter(AdvantageMapping mapping, AdvantageEntityPolicy policy, IQueryProvider provider)
				{
					this.mapping = mapping;
					this.policy = policy;
					this.provider = provider;
				}

				public static Expression Rewrite(AdvantageMapping mapping, AdvantageEntityPolicy policy, Expression expression)
				{
					var finder = new ProviderFinder();
					finder.Find(expression);
					if (finder.Provider == null) return expression;

					return new NavigationPropertyRewriter(mapping, policy, finder.Provider).Visit(expression);
				}

				internal class ProviderFinder : ExpressionVisitor
				{
					public IQueryProvider Provider { get; private set; }
                    
                    public void Find(Expression expression)
                    {
                        this.Visit(expression);
                    }

					protected override Expression VisitConstant(ConstantExpression c)
					{
						if (Provider == null && c.Value is IQueryable q)
						{
							Provider = q.Provider;
						}
						return base.VisitConstant(c);
					}
				}

				protected override Expression VisitMethodCall(MethodCallExpression m)
				{
					// A server-mode grid lists a column's values as GroupBy(r => r.Col).Select(g => g.Key), the Excel filter
					// popup with OrderBy(g => g.Key) in between (DevExpress LinqServerModeCore.GetUniqueValuesStatic):
					// same result as Select(r => r.Col).Distinct(), and the binder gets it wrong the same way on an association.
					if (IsGroupByKeySelect(m, out var groupBy, out var keyOrderings))
					{
						var source = this.Visit(groupBy.Arguments[0]);
						var rewritten = TryRewriteDistinctOverNavigation(source, GetLambda(groupBy.Arguments[1]));
						if (rewritten != null)
							return OrderByValue(rewritten, keyOrderings);
					}

					var groupsOrderedAfterSelect = OrderGroupsAfterSelect(m);
					if (groupsOrderedAfterSelect != null)
						return this.Visit(groupsOrderedAfterSelect);

					if (m.Method.Name == "Distinct" && m.Arguments.Count == 1)
					{
						var source = this.Visit(m.Arguments[0]);

						// Check if source is Select(x => x.Nav.Prop)
						if (source is MethodCallExpression select &&
							select.Method.Name == "Select" &&
							select.Arguments.Count == 2)
						{
							var rewritten = TryRewriteDistinctOverNavigation(select.Arguments[0], GetLambda(select.Arguments[1]));
							if (rewritten != null)
								return rewritten;
						}

						// Reconstruct Distinct with potentially rewritten source
						if (source != m.Arguments[0])
						{
							return Expression.Call(m.Method, source);
						}
					}
                    // Removed potentially aggressive Select rewriting that caused regressions in projections with collections or filters
                    // The Distinct fix is handled by the block above.
                    /*
                    else if (m.Method.Name == "Select" && m.Arguments.Count == 2)
                    {
                        // Check if projection contains navigation properties that need rewriting
                        var source = this.Visit(m.Arguments[0]);
                        var selector = (LambdaExpression)((UnaryExpression)m.Arguments[1]).Operand;
                        var param = selector.Parameters[0];
                        
                        // Find first navigation property in projection
                        var finder = new NavigationFinder(mapping, param);
                        finder.Find(selector.Body);
                        
                        if (finder.FoundNavigation != null)
                        {
                            var nav = finder.FoundNavigation;
                            var entityType = TypeHelper.GetElementType(nav.Type) ?? nav.Type;
                            var member = nav.Member;
                            
                            var rewritten = RewriteSelectToSelectMany(source, param, selector, nav, entityType, member);
                            if (rewritten != null)
                                return rewritten;
                        }
                        
                        if (source != m.Arguments[0])
                        {
                            return Expression.Call(m.Method, source, m.Arguments[1]);
                        }
                    } 
                    */

					return base.VisitMethodCall(m);
				}

				private static LambdaExpression GetLambda(Expression e)
				{
					while (e.NodeType == ExpressionType.Quote)
						e = ((UnaryExpression)e).Operand;
					return e as LambdaExpression;
				}

				/// <summary>
				/// <c>GroupBy(src, key)</c>, then any OrderBy / ThenBy on <c>g.Key</c>, then <c>Select(g =&gt; g.Key)</c>.
				/// <paramref name="keyOrderings"/> lists the ordering methods in the order they apply.
				/// </summary>
				private static bool IsGroupByKeySelect(MethodCallExpression m, out MethodCallExpression groupBy, out List<string> keyOrderings)
				{
					groupBy = null;
					keyOrderings = new List<string>();
					if (m.Method.DeclaringType != typeof(Queryable) || m.Method.Name != "Select" || m.Arguments.Count != 2
						|| !IsGroupingKey(GetLambda(m.Arguments[1])))
						return false;

					var source = m.Arguments[0] as MethodCallExpression;
					while (source != null
						&& source.Method.DeclaringType == typeof(Queryable)
						&& source.Arguments.Count == 2
						&& (source.Method.Name == "OrderBy" || source.Method.Name == "OrderByDescending"
							|| source.Method.Name == "ThenBy" || source.Method.Name == "ThenByDescending")
						&& IsGroupingKey(GetLambda(source.Arguments[1])))
					{
						keyOrderings.Insert(0, source.Method.Name);
						source = source.Arguments[0] as MethodCallExpression;
					}

					if (source == null
						|| source.Method.DeclaringType != typeof(Queryable)
						|| source.Method.Name != "GroupBy"
						|| source.Arguments.Count != 2)
						return false;
					groupBy = source;
					return true;
				}

				/// <summary>
				/// A grid groups an instant feedback list with <c>GroupBy(k).OrderBy(g =&gt; g.Key).Select(g =&gt; new C { P0 = g.Key,
				/// P1 = g.Count() })</c>. Ordered before the Select, the binder no longer ties the count to the GROUP BY and counts
				/// each group with a correlated subquery, which ADS cannot match on a NULL key (a blank code read through an
				/// association): the derived table holds that group as a blank, and the group counted 0 rows. Returns the same
				/// query ordered after the Select on the member that holds the key, which counts with COUNT(*) in the GROUP BY
				/// select; null when the query has another shape.
				/// </summary>
				private static Expression OrderGroupsAfterSelect(MethodCallExpression m)
				{
					if (m.Method.DeclaringType != typeof(Queryable) || m.Method.Name != "Select" || m.Arguments.Count != 2)
						return null;
					var selector = GetLambda(m.Arguments[1]);
					if (selector == null || selector.Parameters.Count != 1 || IsGroupingKey(selector))
						return null;
					var keyMember = MemberHoldingGroupingKey(selector);
					if (keyMember == null)
						return null;

					var orderings = new List<string>();
					var source = m.Arguments[0] as MethodCallExpression;
					while (source != null
						&& source.Method.DeclaringType == typeof(Queryable)
						&& source.Arguments.Count == 2
						&& (source.Method.Name == "OrderBy" || source.Method.Name == "OrderByDescending"
							|| source.Method.Name == "ThenBy" || source.Method.Name == "ThenByDescending")
						&& IsGroupingKey(GetLambda(source.Arguments[1])))
					{
						orderings.Insert(0, source.Method.Name);
						source = source.Arguments[0] as MethodCallExpression;
					}

					if (orderings.Count == 0
						|| source == null
						|| source.Method.DeclaringType != typeof(Queryable)
						|| source.Method.Name != "GroupBy"
						|| source.Arguments.Count != 2)
						return null;

					var rowType = selector.Body.Type;
					Expression rows = Expression.Call(typeof(Queryable), "Select", new[] { selector.Parameters[0].Type, rowType }, source, Expression.Quote(selector));
					var row = Expression.Parameter(rowType, "r");
					var key = Expression.Lambda(Expression.MakeMemberAccess(row, keyMember), row);
					foreach (var ordering in orderings)
						rows = Expression.Call(typeof(Queryable), ordering, new[] { rowType, key.Body.Type }, rows, Expression.Quote(key));
					return rows;
				}

				// The property of new C { ..., M = g.Key, ... } that holds the grouping key
				private static MemberInfo MemberHoldingGroupingKey(LambdaExpression selector)
				{
					bool IsKey(Expression e) => e is MemberExpression key && key.Expression == selector.Parameters[0] && key.Member.Name == "Key";

					if (selector.Body is MemberInitExpression init)
						return init.Bindings.OfType<MemberAssignment>().FirstOrDefault(b => IsKey(b.Expression))?.Member;

					if (selector.Body is NewExpression nex && nex.Members != null)
					{
						for (int i = 0; i < nex.Members.Count; i++)
						{
							if (!IsKey(nex.Arguments[i]))
								continue;
							var member = nex.Members[i];
							// Anonymous types may list their getters
							if (member is MethodInfo getter && getter.Name.StartsWith("get_"))
								member = nex.Type.GetProperty(getter.Name.Substring(4));
							return member;
						}
					}
					return null;
				}

				private static bool IsGroupingKey(LambdaExpression lambda)
				{
					return lambda != null
						&& lambda.Body is MemberExpression key
						&& key.Expression == lambda.Parameters[0]
						&& key.Member.Name == "Key";
				}

				// The orderings the grid put on g.Key, applied to the distinct values themselves
				private static Expression OrderByValue(Expression values, List<string> orderings)
				{
					var valueType = TypeHelper.GetElementType(values.Type);
					var value = Expression.Parameter(valueType, "k");
					foreach (var ordering in orderings)
						values = Expression.Call(typeof(Queryable), ordering, new[] { valueType, valueType }, values, Expression.Quote(Expression.Lambda(value, value)));
					return values;
				}

				/// <summary>
				/// Distinct values of <c>x.Nav.Prop</c>, also when the grid reaches it through its own projection
				/// (<c>Select(x => new Row { Col = x.Nav.Prop }).Select(r => r.Col)</c>). Null when the selected value is not
				/// a navigation property: the binder handles plain columns correctly.
				/// </summary>
				private Expression TryRewriteDistinctOverNavigation(Expression source, LambdaExpression selector)
				{
					if (selector == null)
						return null;

					var param = selector.Parameters[0];
					var body = selector.Body;
					if (body is MemberExpression projected && projected.Expression == param
						&& TryInlineProjectedMember(source, projected.Member, out var innerSource, out var innerParam, out var binding))
					{
						source = innerSource;
						param = innerParam;
						body = binding;
					}

					if (body is MemberExpression mem
						&& IsNavigationProperty(mem, out var entityType, out var member)
						&& ((MemberExpression)mem.Expression).Expression == param)
					{
						return RewriteToSelectMany(source, param, mem, entityType, member);
					}
					return null;
				}

				/// <summary>
				/// <c>Select(src, p =&gt; new Row { M = expr, ... })</c> read back as <c>r.M</c>: returns <c>src</c>, <c>p</c> and <c>expr</c>.
				/// The filter the grid put on the rows (<c>Where(r =&gt; ...)</c> on top of the projection) moves onto <c>src</c>,
				/// each <c>r.N</c> replaced by the expression it projects.
				/// </summary>
				private static bool TryInlineProjectedMember(Expression source, MemberInfo member, out Expression innerSource, out ParameterExpression innerParam, out Expression binding)
				{
					innerSource = null;
					innerParam = null;
					binding = null;

					var filters = new List<LambdaExpression>();
					while (source is MethodCallExpression where
						&& where.Method.DeclaringType == typeof(Queryable)
						&& where.Method.Name == "Where"
						&& where.Arguments.Count == 2)
					{
						var filter = GetLambda(where.Arguments[1]);
						if (filter == null || filter.Parameters.Count != 1)
							return false;
						filters.Insert(0, filter);
						source = where.Arguments[0];
					}

					if (!(source is MethodCallExpression select)
						|| select.Method.DeclaringType != typeof(Queryable)
						|| select.Method.Name != "Select"
						|| select.Arguments.Count != 2)
						return false;
					var projector = GetLambda(select.Arguments[1]);
					if (projector == null || projector.Parameters.Count != 1)
						return false;

					binding = GetProjectedBinding(projector.Body, member.Name);
					if (binding == null)
						return false;

					innerSource = select.Arguments[0];
					innerParam = projector.Parameters[0];
					foreach (var filter in filters)
					{
						var predicate = ProjectedMemberInliner.Inline(filter.Body, filter.Parameters[0], projector.Body);
						if (predicate == null)
							return false;
						innerSource = Expression.Call(typeof(Queryable), "Where", new[] { innerParam.Type }, innerSource, Expression.Quote(Expression.Lambda(predicate, innerParam)));
					}
					return true;
				}

				private static Expression GetProjectedBinding(Expression projection, string memberName)
				{
					if (projection is MemberInitExpression init)
						return init.Bindings.OfType<MemberAssignment>().FirstOrDefault(b => b.Member.Name == memberName)?.Expression;

					if (projection is NewExpression nex && nex.Members != null)
					{
						for (int i = 0; i < nex.Members.Count; i++)
						{
							if (nex.Members[i].Name == memberName || nex.Members[i].Name == "get_" + memberName)
								return nex.Arguments[i];
						}
					}
					return null;
				}

				/// <summary>
				/// A predicate on the projected rows rewritten on the projection's source. Null when it reads the row
				/// other than through a projected member.
				/// </summary>
				class ProjectedMemberInliner : ExpressionVisitor
				{
					private readonly ParameterExpression row;
					private readonly Expression projection;
					private bool failed;

					private ProjectedMemberInliner(ParameterExpression row, Expression projection)
					{
						this.row = row;
						this.projection = projection;
					}

					public static Expression Inline(Expression predicate, ParameterExpression row, Expression projection)
					{
						var inliner = new ProjectedMemberInliner(row, projection);
						var result = inliner.Visit(predicate);
						return inliner.failed ? null : result;
					}

					protected override Expression VisitMemberAccess(MemberExpression m)
					{
						if (m.Expression != row)
							return base.VisitMemberAccess(m);

						var binding = GetProjectedBinding(projection, m.Member.Name);
						if (binding == null)
							failed = true;
						return binding ?? m;
					}

					protected override Expression VisitParameter(ParameterExpression p)
					{
						if (p == row)
							failed = true;
						return p;
					}
				}

                class NavigationFinder : ExpressionVisitor
                {
                    private AdvantageMapping mapping;
                    private ParameterExpression param;
                    public MemberExpression FoundNavigation { get; private set; }

                    public NavigationFinder(AdvantageMapping mapping, ParameterExpression param)
                    {
                        this.mapping = mapping;
                        this.param = param;
                    }

                    protected override Expression VisitMemberAccess(MemberExpression m)
                    {
                        if (FoundNavigation == null && m.Expression == param && 
                            mapping.IsRelationship(mapping.GetEntity(m.Expression.Type), m.Member))
                        {
                            FoundNavigation = m;
                            return m;
                        }
                        return base.VisitMemberAccess(m);
                    }

                    public void Find(Expression expression)
                    {
                        this.Visit(expression);
                    }
                }

				private Expression RewriteSelectToSelectMany(Expression source, ParameterExpression param, LambdaExpression selector, MemberExpression nav, Type relatedType, MemberInfo relationMember)
				{
					// Rewrite: source.Select(x => new { P = x.Nav.Prop })
					// To: source.SelectMany(x => Table<Related>.Where(y => y.PK == x.FK).DefaultIfEmpty(), (x, y) => new { P = y.Prop })
					
					// 1. Build Collection Selector: x => Table<Related>.Where(...)
					var relatedTable = this.provider.CreateQuery(
                        Expression.Call(
                            typeof(Queryable), 
                            "AsQueryable", 
                            new[] { relatedType }, 
                            Expression.Constant(Activator.CreateInstance(typeof(List<>).MakeGenericType(relatedType)))
                        )
                    );
					
					var getTableMethod = this.provider.GetType().GetMethod("GetTable", Type.EmptyTypes).MakeGenericMethod(relatedType);
					var tableQuery = getTableMethod.Invoke(this.provider, null);
					var tableExpression = Expression.Constant(tableQuery);

					var yParam = Expression.Parameter(relatedType, "y");
					var entity = mapping.GetEntity(param.Type);
					var relatedEntity = mapping.GetEntity(relatedType);
					
					var fkMembers = mapping.GetAssociationKeyMembers(entity, relationMember).ToList();
					var pkMembers = mapping.GetAssociationRelatedKeyMembers(entity, relationMember).ToList();
					
                    if (fkMembers.Count == 0 || pkMembers.Count == 0) return null;

					Expression whereBody = null;
					for (int i = 0; i < fkMembers.Count; i++)
					{
						var fk = Expression.MakeMemberAccess(param, fkMembers[i]);
						var pk = Expression.MakeMemberAccess(yParam, pkMembers[i]);
						var eq = Expression.Equal(pk, fk);
						whereBody = (whereBody == null) ? eq : Expression.AndAlso(whereBody, eq);
					}
					
					var whereLambda = Expression.Lambda(whereBody, yParam);
					
					var whereCall = Expression.Call(
						typeof(Queryable),
						"Where",
						new[] { relatedType },
						tableExpression,
						whereLambda
					);
					
                    // Use reflection to find DefaultIfEmpty to avoid ambiguity or resolution issues
                    var defaultIfEmptyMethod = typeof(Queryable).GetMethods()
                        .First(m => m.Name == "DefaultIfEmpty" && m.GetParameters().Length == 1)
                        .MakeGenericMethod(relatedType);

					var defaultIfEmptyCall = Expression.Call(
                        defaultIfEmptyMethod,
						whereCall
					);

                    // Explicitly specify the delegate type to match SelectMany signature (IEnumerable instead of IQueryable)
                    var enumerableType = typeof(IEnumerable<>).MakeGenericType(relatedType);
                    var funcType = typeof(Func<,>).MakeGenericType(param.Type, enumerableType);
                    
                    // Note: We avoid Expression.Convert(defaultIfEmptyCall, enumerableType) here because 
                    // QueryBinder in IQToolkit expects the collection selector to be a MethodCall to DefaultIfEmpty directly.
                    // If we wrap it in a Convert, QueryBinder fails to recognize the DefaultIfEmpty call and throws 
                    // "The expression of type ... is not a sequence".
                    var collectionSelector = Expression.Lambda(funcType, defaultIfEmptyCall, param);

					// 2. Build Result Selector: (x, y) => new { P = y.Prop }
					// We need to replace occurrences of x.Nav with y in the original selector body
					var replacer = new NavigationReplacer(nav, yParam);
					replacer.Replace(selector.Body);
					var newBody = replacer.Result;
					
					var resultSelector = Expression.Lambda(newBody, param, yParam);
					
					// 3. Call SelectMany
					// There are two SelectMany overloads with 3 parameters:
					// 1. SelectMany(source, Func<T, IEnumerable<R>>, Func<T, R, TResult>) - what we need
					// 2. SelectMany(source, Func<T, int, IEnumerable<R>>, Func<T, R, TResult>) - has index parameter
					// We need the one where the collection selector is Func<TSource, IEnumerable<TCollection>>
					// (2 generic args), not Func<TSource, int, IEnumerable<TCollection>> (3 generic args)
                    var selectManyMethod = typeof(Queryable).GetMethods()
                        .First(m => m.Name == "SelectMany" 
							&& m.GetParameters().Length == 3
							&& m.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments().Length == 2)
                        .MakeGenericMethod(param.Type, relatedType, selector.Body.Type);

					return Expression.Call(
                        selectManyMethod,
						source,
						Expression.Quote(collectionSelector),
						Expression.Quote(resultSelector)
					);
				}

				class NavigationReplacer : ExpressionVisitor
				{
					private MemberExpression target;
					private Expression replacement;
					public Expression Result { get; private set; }

					public NavigationReplacer(MemberExpression target, Expression replacement)
					{
						this.target = target;
						this.replacement = replacement;
					}

					public void Replace(Expression expression)
					{
						this.Result = this.Visit(expression);
					}

					protected override Expression VisitMemberAccess(MemberExpression m)
					{
						if (m.Member == target.Member && m.Expression == target.Expression)
						{
							return replacement;
						}
						return base.VisitMemberAccess(m);
					}
				}

				private bool IsNavigationProperty(MemberExpression m, out Type entityType, out MemberInfo member)
				{
					entityType = null;
					member = null;
					
					// Check for x.Nav.Prop pattern
					if (m.Expression is MemberExpression nav && 
						nav.Expression is ParameterExpression && 
						mapping.IsRelationship(mapping.GetEntity(nav.Expression.Type), nav.Member))
					{
						entityType = TypeHelper.GetElementType(nav.Type) ?? nav.Type;
						member = nav.Member;
						return true;
					}
					return false;
				}

				private Expression RewriteToSelectMany(Expression source, ParameterExpression param, MemberExpression mem, Type relatedType, MemberInfo relationMember)
				{
					// Construct: source.SelectMany(x => Table<Related>.Where(y => y.PK == x.FK), (x, y) => y.Prop)
					
					var relatedTable = this.provider.CreateQuery(
                        Expression.Call(
                            typeof(Queryable), 
                            "AsQueryable", 
                            new[] { relatedType }, 
                            Expression.Constant(Activator.CreateInstance(typeof(List<>).MakeGenericType(relatedType)))
                        )
                    );
					
					var getTableMethod = this.provider.GetType().GetMethod("GetTable", Type.EmptyTypes).MakeGenericMethod(relatedType);
					var tableQuery = getTableMethod.Invoke(this.provider, null);
					var tableExpression = Expression.Constant(tableQuery);

					// Build Where lambda: y => y.PK == x.FK
					var yParam = Expression.Parameter(relatedType, "y");
					
					var entity = mapping.GetEntity(param.Type);
					var relatedEntity = mapping.GetEntity(relatedType);
					
					var fkMembers = mapping.GetAssociationKeyMembers(entity, relationMember).ToList();
					var pkMembers = mapping.GetAssociationRelatedKeyMembers(entity, relationMember).ToList();
					
                    if (fkMembers.Count == 0 || pkMembers.Count == 0) return null;

					// Same join condition as GetMemberExpression builds for the association, so the distinct values are
					// the ones the projection shows: key equality, blank CHAR key guard, association filters.
					var whereBody = BuildAssociationCondition(param, yParam, entity, relatedEntity, relationMember, fkMembers, pkMembers);
					var whereLambda = Expression.Lambda(whereBody, yParam);

					// Call Where
					var whereCall = Expression.Call(
						typeof(Queryable),
						"Where",
						new[] { relatedType },
						tableExpression,
						Expression.Quote(whereLambda)
					);

					// LEFT join: a row without a related record (blank or unknown code) contributes NULL, as in the projection.
					var defaultIfEmptyMethod = typeof(Queryable).GetMethods()
						.First(dm => dm.Name == "DefaultIfEmpty" && dm.GetParameters().Length == 1)
						.MakeGenericMethod(relatedType);
					var defaultIfEmptyCall = Expression.Call(defaultIfEmptyMethod, whereCall);

                    // Construct lambda with explicit return type IEnumerable<T> to satisfy SelectMany signature
                    // while keeping the body as IQueryable (which QueryBinder understands)
                    var funcType = typeof(Func<,>).MakeGenericType(param.Type, typeof(IEnumerable<>).MakeGenericType(relatedType));
                    var collectionSelector = Expression.Lambda(funcType, defaultIfEmptyCall, param);

					// Build ResultSelector: (x, y) => y.Prop
					// mem is x.Nav.Prop. We want y.Prop.
					// mem.Member is Prop.
					var propAccess = Expression.MakeMemberAccess(yParam, mem.Member);
					var resultSelector = Expression.Lambda(propAccess, param, yParam);
					
					// Call SelectMany
					var selectManyCall = Expression.Call(
						typeof(Queryable),
						"SelectMany",
						new[] { param.Type, relatedType, mem.Type },
						source,
						Expression.Quote(collectionSelector),
						Expression.Quote(resultSelector)
					);
					
                    // Rewrite Distinct to GroupBy(x => x).Select(g => g.Key)
                    // This forces a subquery that RedundantSubqueryRemover respects (usually)
                    // and avoids the Distinct-loss issue with Count.
                    
                    var keyParam = Expression.Parameter(mem.Type, "k");
                    var groupByCall = Expression.Call(
                        typeof(Queryable),
                        "GroupBy",
                        new[] { mem.Type, mem.Type },
                        selectManyCall,
                        Expression.Quote(Expression.Lambda(keyParam, keyParam))
                    );
                    
                    var groupType = typeof(IGrouping<,>).MakeGenericType(mem.Type, mem.Type);
                    var groupParam = Expression.Parameter(groupType, "g");
                    var keyAccess = Expression.MakeMemberAccess(groupParam, groupType.GetProperty("Key"));
                    
                    return Expression.Call(
                        typeof(Queryable),
                        "Select",
                        new[] { groupType, mem.Type },
                        groupByCall,
                        Expression.Quote(Expression.Lambda(keyAccess, groupParam))
                    );
				}

				private Expression BuildAssociationCondition(ParameterExpression param, ParameterExpression yParam, MappingEntity entity, MappingEntity relatedEntity, MemberInfo relationMember, List<MemberInfo> fkMembers, List<MemberInfo> pkMembers)
				{
					Expression condition = null;
					for (int i = 0; i < fkMembers.Count; i++)
					{
						var fk = Expression.MakeMemberAccess(param, fkMembers[i]);
						var pk = Expression.MakeMemberAccess(yParam, pkMembers[i]);
						var eq = Expression.Equal(pk, fk);
						condition = (condition == null) ? eq : Expression.AndAlso(condition, eq);

						if (mapping.IsSingletonRelationship(entity, relationMember))
						{
							var nonEmpty = BuildStringKeyNonEmptyPredicate(fk);
							if (nonEmpty != null)
								condition = Expression.AndAlso(condition, nonEmpty);
						}
					}

					var policyFilter = policy?.GetAssociationFilter(relationMember);
					if (policyFilter != null)
						condition = Expression.AndAlso(condition, ExpressionReplacer.Replace(policyFilter.Body, policyFilter.Parameters[0], yParam));

					var filterAttr = relationMember.GetCustomAttributes(typeof(AssociationFilterAttribute), true)
						.Cast<AssociationFilterAttribute>()
						.FirstOrDefault();
					if (filterAttr != null && !string.IsNullOrWhiteSpace(filterAttr.Column) && !string.IsNullOrWhiteSpace(filterAttr.Value))
					{
						var filterMember = relatedEntity.StaticType.GetProperty(filterAttr.Column) ??
							(MemberInfo)relatedEntity.StaticType.GetField(filterAttr.Column);
						if (filterMember != null && mapping.IsColumn(relatedEntity, filterMember))
						{
							var filterValue = Expression.Constant(filterAttr.Value, TypeHelper.GetMemberType(filterMember));
							condition = Expression.AndAlso(condition, Expression.Equal(Expression.MakeMemberAccess(yParam, filterMember), filterValue));
						}
					}

					return condition;
				}
			}
		}

		/// <summary>
		/// Expands composite fields in SELECT projections BEFORE binding.
		/// Rewrites e.g. locgen.DTDepartMateriel to
		/// new LocGen { DATEDEP = locgen.DATEDEP, HEUREDEP = locgen.HEUREDEP }.DTDepartMateriel
		/// so both backing columns are selected and the composite getter merges date+time client-side.
		/// Only rewrites when inside a MemberInit or New expression (DTO creation).
		/// </summary>
		private class CompositeFieldProjectionExpander : ExpressionVisitor
		{
			private readonly AdvantageMapping mapping;
			private bool insideProjection = false;

			private CompositeFieldProjectionExpander(AdvantageMapping mapping)
			{
				this.mapping = mapping;
			}

			public static Expression Expand(Expression expression, AdvantageMapping mapping)
			{
				return new CompositeFieldProjectionExpander(mapping).Visit(expression);
			}

			protected override Expression VisitMemberInit(MemberInitExpression node)
			{
				// We're inside a projection (DTO creation)
				bool wasInside = insideProjection;
				insideProjection = true;
				var result = base.VisitMemberInit(node);
				insideProjection = wasInside;
				return result;
			}

			protected override NewExpression VisitNew(NewExpression node)
			{
				// We're inside a projection (anonymous type or DTO creation)
				bool wasInside = insideProjection;
				insideProjection = true;
				var result = base.VisitNew(node);
				insideProjection = wasInside;
				return result;
			}

			protected override Expression VisitMemberAccess(MemberExpression m)
			{
				// Visit the source first
				var source = this.Visit(m.Expression);

				// Only rewrite virtual fields when inside a projection
				if (insideProjection && m.Expression != null)
				{
					var expanded = ExpandCompositeProjection(m.Member, source ?? m.Expression);
					if (expanded != null)
						return expanded;

					// CharDateTimeField: expand to minimal entity with single backing CHAR member
					if (HasCharDateTimeFieldAttribute(m.Member))
					{
						var charAttr = GetCharDateTimeFieldAttribute(m.Member);
						if (charAttr != null)
						{
							var entityType = m.Expression.Type;
							var charMember = (MemberInfo)entityType.GetProperty(charAttr.Member) ??
							                 entityType.GetField(charAttr.Member);

							if (charMember != null)
							{
								var minimalEntity = Expression.MemberInit(
									Expression.New(entityType),
									Expression.Bind(charMember, Expression.MakeMemberAccess(source, charMember))
								);
								return Expression.MakeMemberAccess(minimalEntity, m.Member);
							}
						}
					}
				}

				// Reconstruct if source changed
				if (source != m.Expression)
					return Expression.MakeMemberAccess(source, m.Member);

				return m;
			}

			// new Entity { Date=..., Time=... }.Composite → getter reconstitutes full DateTime client-side
			private static Expression ExpandCompositeProjection(MemberInfo compositeMember, Expression entitySource)
			{
				if (entitySource == null)
					return null;

				var attr = GetCompositeFieldAttribute(compositeMember);
				if (attr == null)
					return null;

				var entityType = entitySource.Type;
				var dateMember = (MemberInfo)entityType.GetProperty(attr.DateMember) ??
				                 entityType.GetField(attr.DateMember);
				var timeMember = (MemberInfo)entityType.GetProperty(attr.TimeMember) ??
				                 entityType.GetField(attr.TimeMember);

				if (dateMember == null || timeMember == null)
					return null;

				var ctor = entityType.GetConstructor(Type.EmptyTypes);
				if (ctor == null)
					return null;

				var minimalEntity = Expression.MemberInit(
					Expression.New(ctor),
					Expression.Bind(dateMember, Expression.MakeMemberAccess(entitySource, dateMember)),
					Expression.Bind(timeMember, Expression.MakeMemberAccess(entitySource, timeMember)));

				return Expression.MakeMemberAccess(minimalEntity, compositeMember);
			}
		}

		/// <summary>
		/// Expands composite field member accesses in SELECT projections.
		/// Replaces lg.DTDEP with new LocGen { DATEDEP = ..., HEUREDEP = ... }.DTDEP
		/// so both underlying columns are selected and the getter is called client-side.
		/// </summary>
		private class CompositeFieldExpander : DbExpressionVisitor
		{
			public static Expression Expand(Expression expression)
			{
				return new CompositeFieldExpander().Visit(expression);
			}

			protected override Expression VisitMemberAccess(MemberExpression m)
			{
				var source = this.Visit(m.Expression);
				
				// PRIORITY 1: Handle property access on composite.Value (e.g., composite.Value.Date)
				// This is the DevExpress pattern: .DATEDEP.Value.Date where DATEDEP is a projected composite field
				if (source != null && source.NodeType == ExpressionType.MemberAccess)
				{
					var sourceMember = (MemberExpression)source;
					
					// Check if source is accessing .Value on a nullable composite field
					// Pattern: compositeField.Value.Date
					if (sourceMember.Member.Name == "Value" && 
					    sourceMember.Expression is MemberExpression innerMember &&
					    TypeHelper.IsNullableType(innerMember.Type) &&
					    HasCompositeFieldAttribute(innerMember.Member))
					{
						// We need to expand the composite first, then apply both .Value and the property
						var expanded = ExpandCompositeField(innerMember);
						if (expanded != null)
						{
							// Apply .Value to the expanded composite
							var withValue = Expression.MakeMemberAccess(expanded, sourceMember.Member);
							// Then apply the final property (Date, Hour, etc.)
							return Expression.MakeMemberAccess(withValue, m.Member);
						}
					}
					
					// Check if source is directly a composite field access  
					// Pattern: compositeField.Date (without .Value - non-nullable composite)
					if (HasCompositeFieldAttribute(sourceMember.Member))
					{
						// Expand composite, then apply the property
						var expanded = ExpandCompositeField(sourceMember);
						if (expanded != null)
						{
							return Expression.MakeMemberAccess(expanded, m.Member);
						}
					}
				}
				
				// PRIORITY 2: Handle .Value access on Nullable<T>
				// When accessing .Value on a nullable composite field, we need to check the underlying composite field first
				if (m.Member.Name == "Value" && TypeHelper.IsNullableType(m.Expression?.Type))
				{
					var underlyingType = TypeHelper.GetNonNullableType(m.Expression.Type);
					
					// The source might be a composite field access
					// e.g., locgen.DTDepartMateriel.Value where DTDepartMateriel is DateTime?
					// We need to expand the composite field first, then handle the .Value
					if (source != null && source.NodeType == ExpressionType.MemberAccess)
					{
						var innerMember = (MemberExpression)source;
						if (HasCompositeFieldAttribute(innerMember.Member))
						{
							// Expand the composite field first
							var expanded = ExpandCompositeField(innerMember);
							if (expanded != null)
							{
								// Then access .Value on the expanded result
								return Expression.MakeMemberAccess(expanded, m.Member);
							}
						}
					}
					
					// Not a composite field, continue normally
					if (source != m.Expression)
						return Expression.MakeMemberAccess(source, m.Member);
					return m;
				}
				
			// PRIORITY 3: Handle direct composite/CharDateTime field access
			if (HasCompositeFieldAttribute(m.Member) || HasCharDateTimeFieldAttribute(m.Member))
			{
				var expanded = ExpandCompositeField(m);
				if (expanded != null)
					return expanded;
			}
			
			// PRIORITY 4: Handle composite/CharDateTime field through entity expression
			if (source != null && 
		    source.NodeType == (ExpressionType)DbExpressionType.Entity && 
		    (HasCompositeFieldAttribute(m.Member) || HasCharDateTimeFieldAttribute(m.Member)))
			{
				var expanded = ExpandFromEntity((EntityExpression)source, m.Member);
				if (expanded != null)
					return expanded;
			}
				
				if (source != m.Expression)
					return Expression.MakeMemberAccess(source, m.Member);
				
				return m;
			}
			
			private Expression ExpandCompositeField(MemberExpression m)
			{
				// For composite fields accessed through entity expressions
				if (m.Expression != null && m.Expression.NodeType == (ExpressionType)DbExpressionType.Entity)
				{
					var entityExpr = (EntityExpression)m.Expression;
					return ExpandFromEntity(entityExpr, m.Member);
				}
				
				// For other composite field accesses, we can't expand here
				// They should have been rewritten by AdvantageCompositeFieldRewriter
				return null;
			}
			
		private Expression ExpandFromEntity(EntityExpression entityExpr, MemberInfo virtualMember)
		{
			// CompositeField: two backing columns (date + time)
			var compositeAttr = GetCompositeFieldAttribute(virtualMember);
			if (compositeAttr != null)
			{
				var dateMember = entityExpr.Entity.StaticType.GetProperty(compositeAttr.DateMember) ?? 
					(MemberInfo)entityExpr.Entity.StaticType.GetField(compositeAttr.DateMember);
				var timeMember = entityExpr.Entity.StaticType.GetProperty(compositeAttr.TimeMember) ?? 
					(MemberInfo)entityExpr.Entity.StaticType.GetField(compositeAttr.TimeMember);
				
				var dateExpr = FindMemberInEntity(entityExpr.Expression, dateMember);
				var timeExpr = FindMemberInEntity(entityExpr.Expression, timeMember);
				
				if (dateExpr != null && timeExpr != null)
				{
					var minimalEntity = Expression.MemberInit(
						Expression.New(entityExpr.Entity.RuntimeType),
						Expression.Bind(dateMember, dateExpr),
						Expression.Bind(timeMember, timeExpr)
					);
					return Expression.MakeMemberAccess(minimalEntity, virtualMember);
				}
				return null;
			}

			// CharDateTimeField: single backing CHAR column
			var charAttr = GetCharDateTimeFieldAttribute(virtualMember);
			if (charAttr != null)
			{
				var charMember = entityExpr.Entity.StaticType.GetProperty(charAttr.Member) ?? 
					(MemberInfo)entityExpr.Entity.StaticType.GetField(charAttr.Member);

				var charExpr = FindMemberInEntity(entityExpr.Expression, charMember);

				if (charExpr != null)
				{
					var minimalEntity = Expression.MemberInit(
						Expression.New(entityExpr.Entity.RuntimeType),
						Expression.Bind(charMember, charExpr)
					);
					return Expression.MakeMemberAccess(minimalEntity, virtualMember);
				}
				return null;
			}

			return null;
		}
			
			private Expression FindMemberInEntity(Expression entityExpression, MemberInfo member)
			{
				if (entityExpression is MemberInitExpression minit)
				{
					foreach (var binding in minit.Bindings.OfType<MemberAssignment>())
					{
						if (binding.Member.Name == member.Name)
							return binding.Expression;
					}
				}
				else if (entityExpression is NewExpression nex && nex.Members != null)
				{
					for (int i = 0; i < nex.Members.Count; i++)
					{
						if (nex.Members[i].Name == member.Name)
							return nex.Arguments[i];
					}
				}
				
				return null;
			}
		}

		/// <summary>
		/// Fixes GROUP BY expressions that reference columns from projections with navigation properties.
		/// When grouping by a property from an anonymous type projection that includes navigation properties,
		/// the GROUP BY clause must correctly reference the underlying column expression.
		/// The issue is that ProjectColumns might create a new column, but the GROUP BY needs to reference
		/// the column from the underlying projection's SELECT, not the current SELECT.
		/// </summary>
		private class GroupByColumnFixer : DbExpressionVisitor
		{
			public static Expression Fix(Expression expression)
			{
				return new GroupByColumnFixer().Visit(expression);
			}

			protected override Expression VisitSelect(SelectExpression select)
			{
				select = (SelectExpression)base.VisitSelect(select);

				if (select.GroupBy != null && select.GroupBy.Count > 0 && select.From != null)
				{
					// Check if FROM is a ProjectionExpression (subquery)
					if (select.From is ProjectionExpression fromProj)
					{
						// Fix GROUP BY expressions to reference columns from the FROM projection
						var fixedGroupBy = new List<Expression>();
						foreach (var groupExpr in select.GroupBy)
						{
							var fixedExpr = FixGroupByExpression(groupExpr, select, fromProj);
							fixedGroupBy.Add(fixedExpr);
						}

						if (fixedGroupBy.Count > 0 && !fixedGroupBy.SequenceEqual(select.GroupBy))
						{
							select = new SelectExpression(
								select.Alias,
								select.Columns,
								select.From,
								select.Where,
								select.OrderBy,
								fixedGroupBy,
								select.IsDistinct,
								select.Skip,
								select.Take,
								select.IsReverse
							);
						}
					}
				}

			return select;
		}

			private Expression FixGroupByExpression(Expression groupExpr, SelectExpression select, ProjectionExpression fromProj)
			{
				// If GROUP BY references a ColumnExpression, we need to ensure it references
				// the correct underlying column, especially when the FROM is a projection with joins
				if (groupExpr is ColumnExpression colExpr)
				{
					// Check if this column references the FROM projection's SELECT alias
					// (This happens when ProjectColumns creates columns for the GROUP BY in QueryBinder.BindGroupBy)
					if (colExpr.Alias == fromProj.Select.Alias)
					{
						// Try to find the corresponding column in the FROM projection's SELECT
						// by matching the column name
						var matchingColumn = fromProj.Select.Columns.FirstOrDefault(c => c.Name == colExpr.Name);
						if (matchingColumn != null)
						{
							// Use the expression from the FROM projection's column directly
							// This ensures we reference the actual underlying column (which might be from a joined table)
							// rather than the intermediate projection column
							
							// If it's a ColumnExpression, we can use it as-is (it already has the correct alias)
							// If it's a more complex expression, we use it directly
							// BUT: Avoid returning a ProjectionExpression into a GROUP BY clause
							if (!(matchingColumn.Expression is ProjectionExpression))
							{
								return matchingColumn.Expression;
							}
						}
					}
				}

				return groupExpr;
			}
		}
	}
}

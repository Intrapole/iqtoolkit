using IQToolkit.Data.Common;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq.Expressions;

namespace IQToolkit.Data.Advantage
{
	public class AdvantageFormatter : SqlFormatter
	{
		private readonly HashSet<TableAlias> _tables = new HashSet<TableAlias>();

		public AdvantageFormatter(QueryLanguage language) : base(language) { }

		protected override void WriteParameterName(string name)
		{
			// Always use positional parameter marker for Advantage
			this.Write(":" + name);
		}

		public static string Format(Expression expression, QueryLanguage language)
		{
			var formatter = new AdvantageFormatter(language);
			formatter.Visit(expression);
			return formatter.ToString();
		}

		protected override Expression VisitBinary(BinaryExpression b)
		{
			if ((b.NodeType == ExpressionType.OrElse || b.NodeType == ExpressionType.Or) && this.WriteRecordNumberChain(b))
			{
				return b;
			}

			// For equality/inequality comparisons, check if we're comparing with an enum column
			if (b.NodeType == ExpressionType.Equal || b.NodeType == ExpressionType.NotEqual)
			{
				// Unwrap any Convert expressions to get to the actual column or constant
				Expression left = b.Left;
				Expression right = b.Right;
				
				while (left.NodeType == ExpressionType.Convert || left.NodeType == ExpressionType.ConvertChecked)
				{
					left = ((UnaryExpression)left).Operand;
				}
				
				while (right.NodeType == ExpressionType.Convert || right.NodeType == ExpressionType.ConvertChecked)
				{
					right = ((UnaryExpression)right).Operand;
				}

				var leftColumn = left as ColumnExpression;
				var rightColumn = right as ColumnExpression;
				var leftConst = left as ConstantExpression;
				var rightConst = right as ConstantExpression;

				// Determine which side is the column and which is the constant
				ColumnExpression enumColumn = null;
				ConstantExpression constValue = null;

				if (leftColumn != null && IsCharColumn(leftColumn) && rightConst != null)
				{
					enumColumn = leftColumn;
					constValue = rightConst;
				}
				else if (rightColumn != null && IsCharColumn(rightColumn) && leftConst != null)
				{
					enumColumn = rightColumn;
					constValue = leftConst;
				}

				if (enumColumn != null && constValue != null && constValue.Value != null)
				{
					// We have a CHAR(1) column being compared to a constant
					// Check if the constant is an integer (likely a converted enum)
					if (constValue.Value is int intValue)
					{
						// Convert to char and write the comparison directly
						char charValue = (char)intValue;
						
						this.Visit(b.Left);  // Use original left side to preserve any Convert
						this.Write(b.NodeType == ExpressionType.Equal ? " = " : " <> ");
						this.Write("'");
						this.Write(charValue.ToString());
						this.Write("'");
						
						return b;
					}
				}
			}

			return base.VisitBinary(b);
		}

		private bool IsCharColumn(ColumnExpression column)
		{
			// Check if this column is mapped as CHAR(1)
			if (column.QueryType is SqlQueryType sqlType)
			{
				// Check if it's a CHAR type with length 1 (indicating an enum)
				if (sqlType.SqlType == SqlType.Char && sqlType.Length == 1)
				{
					return true;
				}
			}
			return false;
		}

		protected override Expression VisitConstant(ConstantExpression c)
		{
			if (c.Value != null && c.Type.IsEnum)
			{
				// Convert enum to its ASCII character representation
				int enumIntValue = (int)c.Value;
				char enumChar = (char)enumIntValue;

				this.Write("'");
				this.Write(enumChar.ToString());
				this.Write("'");
				return c;
			}

			return base.VisitConstant(c);
		}

		protected override void WriteColumnName(string name)
		{
			// Always quote column names for Advantage
			this.Write(this.Language.Quote(name));
		}

		protected override Expression VisitFunction(FunctionExpression func)
		{
			if (func.Name == AdvantageMapping.RecordNumberFunction && func.Arguments.Count == 1 && func.Arguments[0] is ColumnExpression column)
			{
				if (!this.IsAds12OrLater)
				{
					this.Write(this.RecordNumberFromRowId(column));
					return func;
				}
				this.Write("RECNO(");
				if (!this.HideColumnAliases)
				{
					this.WriteAliasName(this.GetAliasName(column.Alias));
				}
				this.Write(")");
				return func;
			}
			return base.VisitFunction(func);
		}

		private bool IsAds12OrLater => !(this.Language is AdvantageLanguage language) || language.IsAds12OrLater();

		// The last 6 of ROWID's 18 characters are the record number in base 64. Its first digit is left out: the other 5
		// number a thousand million records, the most a DBF holds.
		private string RecordNumberFromRowId(ColumnExpression column)
		{
			var rowId = this.HideColumnAliases ? "ROWID" : this.GetAliasName(column.Alias) + ".ROWID";
			string number = null;
			for (int position = 14; position <= 18; position++)
			{
				var digit = $"(POSITION(SUBSTRING({rowId},{position},1) IN 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/') - 1)";
				number = number == null ? digit : $"({number} * 64 + {digit})";
			}
			return number;
		}

		// A grid reads a page as "record = a OR record = b OR ...". ADS works the record number out again for each
		// comparison: one IN is 10 times faster on RECNO, 25 times on the ROWID form.
		private bool WriteRecordNumberChain(BinaryExpression chain)
		{
			ColumnExpression record = null;
			var numbers = new List<Expression>();
			if (!ReadRecordNumberChain(chain, ref record, numbers))
			{
				return false;
			}

			this.Write("(");
			this.VisitValue(record);
			this.Write(" IN (");
			for (int i = 0; i < numbers.Count; i++)
			{
				if (i > 0)
				{
					this.Write(", ");
				}
				this.VisitValue(numbers[i]);
			}
			this.Write("))");
			return true;
		}

		private static bool ReadRecordNumberChain(Expression expression, ref ColumnExpression record, List<Expression> numbers)
		{
			if (!(expression is BinaryExpression binary))
			{
				return false;
			}
			if (binary.NodeType == ExpressionType.OrElse || binary.NodeType == ExpressionType.Or)
			{
				return ReadRecordNumberChain(binary.Left, ref record, numbers) && ReadRecordNumberChain(binary.Right, ref record, numbers);
			}
			if (binary.NodeType != ExpressionType.Equal)
			{
				return false;
			}

			var left = WithoutConvert(binary.Left);
			var right = WithoutConvert(binary.Right);
			var column = (IsRecordNumber(left) ? left : right) as ColumnExpression;
			var number = IsRecordNumber(left) ? right : left;
			if (!IsRecordNumber(column) || !(number is ConstantExpression || number is NamedValueExpression)
				|| (record != null && record.Alias != column.Alias))
			{
				return false;
			}
			record = column;
			numbers.Add(number);
			return true;
		}

		private static Expression WithoutConvert(Expression expression)
		{
			while (expression.NodeType == ExpressionType.Convert || expression.NodeType == ExpressionType.ConvertChecked)
			{
				expression = ((UnaryExpression)expression).Operand;
			}
			return expression;
		}

		protected override void AddAliases(Expression expr)
		{
			if (expr is TableExpression table)
			{
				_tables.Add(table.Alias);
			}
			base.AddAliases(expr);
		}

		// On a table the record number is a function. A derived table selects it under its column name, as any other column.
		// An UPDATE or a DELETE has its one table and no alias.
		protected override Expression VisitColumn(ColumnExpression column)
		{
			if (IsRecordNumber(column) && (this.HideColumnAliases || _tables.Contains(column.Alias)))
			{
				return this.VisitFunction(new FunctionExpression(column.Type, AdvantageMapping.RecordNumberFunction, new Expression[] { column }));
			}
			return base.VisitColumn(column);
		}

		internal static bool IsRecordNumber(Expression expression)
		{
			return expression is ColumnExpression column && column.Name == RecordNumberAttribute.ColumnName;
		}

		protected override void WriteTableName(string name)
		{
			// Always quote table names for Advantage
			this.Write(this.Language.Quote(name));
		}

		protected override Expression VisitSelect(SelectExpression select)
		{
			this.AddAliases(select.From);
			this.Write("SELECT ");
			if (select.IsDistinct)
			{
				this.Write("DISTINCT ");
			}

			// Advantage pagination: TOP x [START AT y]. START AT is only valid with TOP.
			// If Skip specified without Take, emit TOP maxint.
			if (select.Take != null || select.Skip != null)
			{
				this.Write("TOP ");
				if (select.Take != null)
				{
					this.Visit(select.Take);
				}
				else
				{
					this.Write(int.MaxValue.ToString());
				}
				if (select.Skip != null)
				{
					this.Write(" START AT ");
					// Advantage START AT is 1-based
					if (select.Skip is ConstantExpression ce && ce.Value is int skipVal)
					{
						this.Write((skipVal + 1).ToString());
					}
					else
					{
						this.Write("(");
						this.Visit(select.Skip);
						this.Write(" + 1)");
					}
				}
				this.Write(" ");
			}

			this.WriteColumns(select.Columns);
			if (select.From != null)
			{
				this.WriteLine(Indentation.Same);
				this.Write("FROM ");
				this.VisitSource(select.From);
			}
			if (select.Where != null)
			{
				this.WriteLine(Indentation.Same);
				this.Write("WHERE ");
				this.VisitPredicate(select.Where);
			}
			if (select.GroupBy != null && select.GroupBy.Count > 0)
			{
				this.WriteLine(Indentation.Same);
				this.Write("GROUP BY ");
				for (int i = 0, n = select.GroupBy.Count; i < n; i++)
				{
					if (i > 0)
					{
						this.Write(", ");
					}
					var alias = GroupByColumnAlias(select, select.GroupBy[i]);
					if (alias != null)
						this.WriteColumnName(alias);
					else
						this.VisitValue(select.GroupBy[i]);
				}
			}
			if (select.OrderBy != null && select.OrderBy.Count > 0)
			{
				this.WriteLine(Indentation.Same);
				this.Write("ORDER BY ");
				// DISTINCT and GROUP BY need the ORDER BY items as written in the SELECT list / GROUP BY
				var mayWrapNumericColumns = !select.IsDistinct && (select.GroupBy == null || select.GroupBy.Count == 0);
				for (int i = 0, n = select.OrderBy.Count; i < n; i++)
				{
					OrderExpression exp = select.OrderBy[i];
					if (i > 0)
					{
						this.Write(", ");
					}
					if (mayWrapNumericColumns && IsNumericColumn(exp.Expression))
					{
						this.Write("(");
						this.VisitValue(exp.Expression);
						this.Write(" + 0)");
					}
					else
					{
						this.VisitValue(exp.Expression);
					}
					if (exp.OrderType != OrderType.Ascending)
					{
						this.Write(" DESC");
					}
				}
			}

			return select;
		}

		// ADS sorts a numeric column that is also selected by evaluating the whole SELECT list for every row before the TOP:
		// a rental list sorted on its amount computed its EXISTS columns for 207,000 rentals (19 s for 128 rows). Sorting on
		// (column + 0) lets ADS evaluate the list for the rows it returns only (0.46 s). One difference: an empty DBF numeric is
		// NULL for ADS and sorted before every value, but NULL + 0 is 0, so it now sorts with the zeros, as it reads and shows.
		// CHAR, DATE and LOGICAL columns do not have the problem. An enum is a CHAR(1) column.
		internal static bool IsNumericColumn(Expression expression)
		{
			if (!(expression is ColumnExpression column))
				return false;
			if (column.QueryType is SqlQueryType sqlType)
			{
				switch (sqlType.SqlType)
				{
					case SqlType.Decimal:
					case SqlType.Float:
					case SqlType.Real:
					case SqlType.Money:
					case SqlType.SmallMoney:
					case SqlType.BigInt:
					case SqlType.Int:
					case SqlType.SmallInt:
					case SqlType.TinyInt:
						return true;
					default:
						return false;
				}
			}
			var type = TypeHelper.GetNonNullableType(column.Type);
			if (type.IsEnum)
				return false;
			switch (Type.GetTypeCode(type))
			{
				case TypeCode.Decimal:
				case TypeCode.Double:
				case TypeCode.Single:
				case TypeCode.Int16:
				case TypeCode.Int32:
				case TypeCode.Int64:
				case TypeCode.Byte:
				case TypeCode.SByte:
				case TypeCode.UInt16:
				case TypeCode.UInt32:
				case TypeCode.UInt64:
					return true;
				default:
					return false;
			}
		}

		protected override Expression VisitMemberAccess(MemberExpression m)
		{
			if (m.Member.DeclaringType == typeof(string))
			{
				switch (m.Member.Name)
				{
					case "Length":
						// Not LEN(): ADS 10 and 11 do not have it, and it counts the padding of a CHAR
						this.Write("LENGTH(");
						this.Visit(m.Expression);
						this.Write(")");
						return m;
				}
			}
			else if (m.Member.DeclaringType == typeof(DateTime) || m.Member.DeclaringType == typeof(DateTimeOffset))
			{
				switch (m.Member.Name)
				{
					case "Day":
						this.Write("DAYOFMONTH("); this.Visit(m.Expression); this.Write(")"); return m;
					case "Month":
						this.Write("MONTH("); this.Visit(m.Expression); this.Write(")"); return m;
					case "Year":
						this.Write("YEAR("); this.Visit(m.Expression); this.Write(")"); return m;
					case "Hour":
						this.Write("HOUR("); this.Visit(m.Expression); this.Write(")"); return m;
					case "Minute":
						this.Write("MINUTE("); this.Visit(m.Expression); this.Write(")"); return m;
					case "Second":
						this.Write("SECOND("); this.Visit(m.Expression); this.Write(")"); return m;
					case "Date":
						// For Advantage, just pass through the underlying expression
						// Date columns don't need conversion, and for timestamp columns
						// Advantage automatically uses only the date part in comparisons
						this.Visit(m.Expression);
						return m;
				}
			}
			// Handle nullable DateTime/DateTimeOffset member access
			// After NullableValueRemover runs, we might have DateTime members on nullable expressions
			else if (TypeHelper.IsNullableType(m.Expression?.Type))
			{
				var underlyingType = TypeHelper.GetNonNullableType(m.Expression.Type);
				
				// Check if the member is from DateTime or DateTimeOffset
				if ((underlyingType == typeof(DateTime) || underlyingType == typeof(DateTimeOffset)) &&
				    (m.Member.DeclaringType == typeof(DateTime) || m.Member.DeclaringType == typeof(DateTimeOffset)))
				{
					switch (m.Member.Name)
					{
						case "Day":
							this.Write("DAYOFMONTH("); this.Visit(m.Expression); this.Write(")"); return m;
						case "Month":
							this.Write("MONTH("); this.Visit(m.Expression); this.Write(")"); return m;
						case "Year":
							this.Write("YEAR("); this.Visit(m.Expression); this.Write(")"); return m;
						case "Hour":
							this.Write("HOUR("); this.Visit(m.Expression); this.Write(")"); return m;
						case "Minute":
							this.Write("MINUTE("); this.Visit(m.Expression); this.Write(")"); return m;
						case "Second":
							this.Write("SECOND("); this.Visit(m.Expression); this.Write(")"); return m;
						case "Date":
							// For Advantage, just pass through the underlying expression
							// Date columns don't need conversion, and for timestamp columns
							// Advantage automatically uses only the date part in comparisons
							this.Visit(m.Expression);
							return m;
					}
				}
			}
			// Handle .Value property on Nullable<T> types
			// In SQL, accessing .Value on a nullable column just means accessing the column itself
			if (m.Member.Name == "Value" && TypeHelper.IsNullableType(m.Expression?.Type))
			{
				// Just visit the underlying expression (the column)
				// SQL doesn't have a concept of .Value - the column is already the value
				this.Visit(m.Expression);
				return m;
			}
			// Handle .HasValue property on Nullable<T> types
			// In SQL, HasValue translates to "IS NOT NULL"
			if (m.Member.Name == "HasValue" && TypeHelper.IsNullableType(m.Expression?.Type))
			{
				this.Write("(");
				this.Visit(m.Expression);
				this.Write(" IS NOT NULL)");
				return m;
			}
			return base.VisitMemberAccess(m);
		}

		protected override Expression VisitMethodCall(MethodCallExpression m)
		{
			// Handle Convert.ToXXX(string) methods - translate to ADS-compatible conversions
			if (m.Method.DeclaringType == typeof(Convert) && m.Arguments.Count == 1)
			{
				var arg = m.Arguments[0];
				
				// Only translate if the argument is a string (column or expression)
				if (arg.Type == typeof(string))
				{
					switch (m.Method.Name)
					{
						case "ToInt32":
							// Avoid VAL() since it's only available in ADS 12+.
							// Prefer CONVERT(expr, SQL_INTEGER) for ADS 10-12 compatibility and to avoid CAST(),
							// which may trigger Unicode DLL loading in some environments.
							// Note: this does not special-case empty strings; ADS will error if the value isn't numeric.
							this.Write("CONVERT(");
							this.Visit(arg);
							this.Write(", SQL_INTEGER)");
							return m;

						case "ToInt16":
						case "ToInt64":
						case "ToDecimal":
						case "ToDouble":
						case "ToSingle":
						case "ToByte":
						case "ToSByte":
						case "ToUInt16":
						case "ToUInt32":
						case "ToUInt64":
							// Without VAL, ADS 10 and 11 refuse a text that is not a number, as they do for ToInt32
							this.Write(this.IsAds12OrLater ? "VAL(" : "CONVERT(");
							this.Visit(arg);
							this.Write(this.IsAds12OrLater ? ")" : ", SQL_DOUBLE)");
							return m;
					}
				}
			}

			if (m.Method.DeclaringType == typeof(string))
			{
				switch (m.Method.Name)
				{
					case "StartsWith":
						this.Write("(");
						this.Visit(m.Object);
						this.Write(" LIKE ");
						this.Visit(m.Arguments[0]);
						this.Write(" + '%')");
						return m;
					case "EndsWith":
						this.Write("(");
						this.Visit(m.Object);
						this.Write(" LIKE '%' + ");
						this.Visit(m.Arguments[0]);
						this.Write(")");
						return m;
					case "Contains":
						this.Write("(");
						this.Visit(m.Object);
						// For FoxPro CDX behavior, LIKE supports % wildcard and + concatenation is fine
						this.Write(" LIKE '%' + ");
						this.Visit(m.Arguments[0]);
						this.Write(" + '%')");
						return m;
					case "Concat":
						IList<Expression> args = m.Arguments;
						if (args.Count == 1 && args[0].NodeType == ExpressionType.NewArrayInit)
						{
							args = ((NewArrayExpression)args[0]).Expressions;
						}
						for (int i = 0, n = args.Count; i < n; i++)
						{
							if (i > 0) this.Write(" + ");
							this.Visit(args[i]);
						}
						return m;
					case "IsNullOrEmpty":
						this.Write("(");
						this.Visit(m.Arguments[0]);
						this.Write(" IS NULL OR ");
						this.Visit(m.Arguments[0]);
						this.Write(" = '')");
						return m;
					case "ToUpper":
						this.Write("UPPER(");
						this.Visit(m.Object);
						this.Write(")");
						return m;
					case "ToLower":
						this.Write("LOWER(");
						this.Visit(m.Object);
						this.Write(")");
						return m;
					case "Replace":
						this.Write("REPLACE(");
						this.Visit(m.Object);
						this.Write(", ");
						this.Visit(m.Arguments[0]);
						this.Write(", ");
						this.Visit(m.Arguments[1]);
						this.Write(")");
						return m;
					case "Substring":
						// Advantage SUBSTRING(string, start, count) with 1-based start
						this.Write("SUBSTRING(");
						this.Visit(m.Object);
						this.Write(", ");
						this.Visit(m.Arguments[0]);
						if (m.Arguments.Count == 2)
						{
							this.Write(", ");
							this.Visit(m.Arguments[1]);
						}
						this.Write(")");
						return m;
					case "Remove":
						// Remove(start) => LEFT(str, start)
						// Remove(start, length) => CONCAT(LEFT(str, start), SUBSTRING(str, start + length + 1))
						if (m.Arguments.Count == 1)
						{
							this.Write("LEFT(");
							this.Visit(m.Object);
							this.Write(", ");
							this.Visit(m.Arguments[0]);
							this.Write(")");
						}
						else
						{
							this.Write("(");
							this.Write("("); // CONCAT emulation with +
							this.Write("LEFT(");
							this.Visit(m.Object);
							this.Write(", ");
							this.Visit(m.Arguments[0]);
							this.Write(") + ");
							this.Write("SUBSTRING(");
							this.Visit(m.Object);
							this.Write(", ");
							// start + length + 1 (1-based)
							this.Visit(m.Arguments[0]);
							this.Write(" + ");
							this.Visit(m.Arguments[1]);
							this.Write(" + 1)");
							this.Write(")");
							this.Write(")");
						}
						return m;
					case "IndexOf":
						if (m.Arguments.Count == 1)
						{
							// Zero-based index: POSITION returns 1-based (0 if not found)
							this.Write("(POSITION(");
							this.Visit(m.Arguments[0]);
							this.Write(" IN ");
							this.Visit(m.Object);
							this.Write(") - 1)");
						}
						else
						{
							// With start index: search in substring and adjust
							this.Write("(CASE WHEN POSITION(");
							this.Visit(m.Arguments[0]);
							this.Write(" IN SUBSTRING(");
							this.Visit(m.Object);
							this.Write(", ");
							this.Visit(m.Arguments[1]);
							this.Write(" + 1)) = 0 THEN -1 ELSE (POSITION(");
							this.Visit(m.Arguments[0]);
							this.Write(" IN SUBSTRING(");
							this.Visit(m.Object);
							this.Write(", ");
							this.Visit(m.Arguments[1]);
							this.Write(" + 1)) + ");
							this.Visit(m.Arguments[1]);
							this.Write(" - 1) END)");
						}
						return m;
					case "Trim":
						this.Write("TRIM(");
						this.Visit(m.Object);
						this.Write(")");
						return m;
				}
			}
			else if (m.Method.DeclaringType == typeof(DateTime))
			{
				switch (m.Method.Name)
				{
					case "op_Subtract":
						if (m.Arguments[1].Type == typeof(DateTime))
						{
							// Difference in milliseconds
							this.Write("TIMESTAMPDIFF(SQL_TSI_FRAC_SECOND, ");
							this.Visit(m.Arguments[1]);
							this.Write(", ");
							this.Visit(m.Arguments[0]);
							this.Write(")");
							return m;
						}
						break;
					case "AddYears":
						this.Write("TIMESTAMPADD(SQL_TSI_YEAR,");
						this.Visit(m.Arguments[0]);
						this.Write(",");
						this.Visit(m.Object);
						this.Write(")");
						return m;
					case "AddMonths":
						this.Write("TIMESTAMPADD(SQL_TSI_MONTH,");
						this.Visit(m.Arguments[0]);
						this.Write(",");
						this.Visit(m.Object);
						this.Write(")");
						return m;
					case "AddDays":
						this.Write("TIMESTAMPADD(SQL_TSI_DAY,");
						this.Visit(m.Arguments[0]);
						this.Write(",");
						this.Visit(m.Object);
						this.Write(")");
						return m;
					case "AddHours":
						this.Write("TIMESTAMPADD(SQL_TSI_HOUR,");
						this.Visit(m.Arguments[0]);
						this.Write(",");
						this.Visit(m.Object);
						this.Write(")");
						return m;
					case "AddMinutes":
						this.Write("TIMESTAMPADD(SQL_TSI_MINUTE,");
						this.Visit(m.Arguments[0]);
						this.Write(",");
						this.Visit(m.Object);
						this.Write(")");
						return m;
					case "AddSeconds":
						this.Write("TIMESTAMPADD(SQL_TSI_SECOND,");
						this.Visit(m.Arguments[0]);
						this.Write(",");
						this.Visit(m.Object);
						this.Write(")");
						return m;
					case "AddMilliseconds":
						this.Write("TIMESTAMPADD(SQL_TSI_FRAC_SECOND,");
						this.Visit(m.Arguments[0]);
						this.Write(",");
						this.Visit(m.Object);
						this.Write(")");
						return m;
				}
			}
			else if (m.Method.DeclaringType == typeof(Decimal))
			{
				switch (m.Method.Name)
				{
					case "Add":
					case "Subtract":
					case "Multiply":
					case "Divide":
					case "Remainder":
						this.Write("(");
						this.VisitValue(m.Arguments[0]);
						this.Write(" ");
						this.Write(GetOperator(m.Method.Name));
						this.Write(" ");
						this.VisitValue(m.Arguments[1]);
						this.Write(")");
						return m;
					case "Negate":
						this.Write("-");
						this.Visit(m.Arguments[0]);
						this.Write("");
						return m;
					case "Ceiling":
					case "Floor":
						this.Write(m.Method.Name.ToUpper());
						this.Write("(");
						this.Visit(m.Arguments[0]);
						this.Write(")");
						return m;
					case "Round":
						if (m.Arguments.Count == 1)
						{
							this.Write("ROUND(");
							this.Visit(m.Arguments[0]);
							this.Write(", 0)");
							return m;
						}
						else if (m.Arguments.Count == 2 && m.Arguments[1].Type == typeof(int))
						{
							this.Write("ROUND(");
							this.Visit(m.Arguments[0]);
							this.Write(", ");
							this.Visit(m.Arguments[1]);
							this.Write(")");
							return m;
						}
						break;
					case "Truncate":
						this.Write("ROUND(");
						this.Visit(m.Arguments[0]);
						this.Write(", 0, 1)");
						return m;
				}
			}
			else if (m.Method.DeclaringType == typeof(Math))
			{
				switch (m.Method.Name)
				{
					case "Abs":
					case "Acos":
					case "Asin":
					case "Atan":
					case "Cos":
					case "Exp":
					case "Log10":
					case "Sin":
					case "Tan":
					case "Sqrt":
					case "Sign":
					case "Ceiling":
					case "Floor":
						this.Write(m.Method.Name.ToUpper());
						this.Write("(");
						this.Visit(m.Arguments[0]);
						this.Write(")");
						return m;
					case "Atan2":
						this.Write("ATN2(");
						this.Visit(m.Arguments[0]);
						this.Write(", ");
						this.Visit(m.Arguments[1]);
						this.Write(")");
						return m;
					case "Log":
						if (m.Arguments.Count == 1)
						{
							goto case "Log10";
						}
						break;
					case "Pow":
						this.Write("POWER(");
						this.Visit(m.Arguments[0]);
						this.Write(", ");
						this.Visit(m.Arguments[1]);
						this.Write(")");
						return m;
					case "Round":
						if (m.Arguments.Count == 1)
						{
							this.Write("ROUND(");
							this.Visit(m.Arguments[0]);
							this.Write(", 0)");
							return m;
						}
						else if (m.Arguments.Count == 2 && m.Arguments[1].Type == typeof(int))
						{
							this.Write("ROUND(");
							this.Visit(m.Arguments[0]);
							this.Write(", ");
							this.Visit(m.Arguments[1]);
							this.Write(")");
							return m;
						}
						break;
					case "Truncate":
						this.Write("ROUND(");
						this.Visit(m.Arguments[0]);
						this.Write(", 0, 1)");
						return m;
				}
			}
			if (m.Method.Name == "ToString")
			{
				if (m.Object.Type != typeof(string))
				{
					this.Write("CAST(");
					this.Visit(m.Object);
					this.Write(" AS SQL_VARCHAR)");
				}
				else
				{
					this.Visit(m.Object);
				}
				return m;
			}
			else if (!m.Method.IsStatic && m.Method.Name == "CompareTo" && m.Method.ReturnType == typeof(int) && m.Arguments.Count == 1)
			{
				this.Write("(CASE WHEN ");
				this.Visit(m.Object);
				this.Write(" = ");
				this.Visit(m.Arguments[0]);
				this.Write(" THEN 0 WHEN ");
				this.Visit(m.Object);
				this.Write(" < ");
				this.Visit(m.Arguments[0]);
				this.Write(" THEN -1 ELSE 1 END)");
				return m;
			}
			else if (m.Method.IsStatic && m.Method.Name == "Compare" && m.Method.ReturnType == typeof(int) && m.Arguments.Count == 2)
			{
				this.Write("(CASE WHEN ");
				this.Visit(m.Arguments[0]);
				this.Write(" = ");
				this.Visit(m.Arguments[1]);
				this.Write(" THEN 0 WHEN ");
				this.Visit(m.Arguments[0]);
				this.Write(" < ");
				this.Visit(m.Arguments[1]);
				this.Write(" THEN -1 ELSE 1 END)");
				return m;
			}
            else if (m.Method.Name == "Contains")
            {
                if (m.Method.DeclaringType != typeof(string))
                {
                    Expression source = null;
                    Expression item = null;

                    if (m.Method.IsStatic && m.Arguments.Count == 2)
                    {
                        source = m.Arguments[0];
                        item = m.Arguments[1];
                    }
                    else if (!m.Method.IsStatic && m.Arguments.Count == 1)
                    {
                        source = m.Object;
                        item = m.Arguments[0];
                    }

                    if (source != null && item != null)
                    {
                        if (source.NodeType == ExpressionType.Constant)
                        {
                            System.Collections.IEnumerable values = ((ConstantExpression)source).Value as System.Collections.IEnumerable;
                            if (values != null)
                            {
                                this.Visit(item);
                                this.Write(" IN (");
                                bool first = true;
                                foreach (object val in values)
                                {
                                    if (!first) this.Write(", ");
                                    this.WriteValue(val);
                                    first = false;
                                }
                                if (first)
                                {
                                    this.Write("NULL");
                                }
                                this.Write(")");
                                return m;
                            }
                        }
                    }
                }
            }
			return base.VisitMethodCall(m);
		}

		protected override Expression VisitConditional(ConditionalExpression c)
		{
			// Advantage SQL supports CASE WHEN syntax
			if (this.IsPredicate(c.Test))
			{
				this.Write("(CASE WHEN ");
				this.VisitPredicate(c.Test);
				this.Write(" THEN ");
				this.VisitValue(c.IfTrue);
				Expression ifFalse = c.IfFalse;
				while (ifFalse != null && ifFalse.NodeType == ExpressionType.Conditional)
				{
					ConditionalExpression fc = (ConditionalExpression)ifFalse;
					this.Write(" WHEN ");
					this.VisitPredicate(fc.Test);
					this.Write(" THEN ");
					this.VisitValue(fc.IfTrue);
					ifFalse = fc.IfFalse;
				}
				if (ifFalse != null)
				{
					this.Write(" ELSE ");
					this.VisitValue(ifFalse);
				}
				this.Write(" END)");
			}
			else
			{
				this.Write("(CASE ");
				this.VisitValue(c.Test);
				this.Write(" WHEN 0 THEN ");
				this.VisitValue(c.IfFalse);
				this.Write(" ELSE ");
				this.VisitValue(c.IfTrue);
				this.Write(" END)");
			}
			return c;
		}

		// String constants written inline (CASE results, IN lists, '') must not break out of the literal.
		// A literal with a non-ASCII character ('Prêt') is a Unicode literal for ADS: comparing, sorting or grouping
		// on it loads ICU, and ADS Local Server fails with error 1500 on clients without icudt40l.dat (our installs).
		// CAST to SQL_CHAR converts it to the code page through Windows and needs no ICU.
		protected override void WriteValue(object value)
		{
			if (value is string text)
			{
				bool ascii = IsAscii(text);
				if (!ascii)
					this.Write("CAST(");
				this.Write("'");
				this.Write(text.Replace("'", "''"));
				this.Write("'");
				if (!ascii)
					this.Write($" AS SQL_CHAR({text.Length}))");
				return;
			}
			if (value is DateTime day && day.TimeOfDay == TimeSpan.Zero)
			{
				this.Write("{d '" + day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "'}");
				return;
			}
			base.WriteValue(value);
		}

		private static bool IsAscii(string text)
		{
			foreach (var ch in text)
			{
				if (ch >= 128)
					return false;
			}
			return true;
		}

		// A computed key (a CASE label) is grouped by its alias in the SELECT list: ADS does not recognise the same
		// expression written twice once it holds parameters (NativeError 2196 "Column not found in GROUP BY clause").
		// ADS resolves a GROUP BY name to a column alias before a base column.
		private static string GroupByColumnAlias(SelectExpression select, Expression groupExpr)
		{
			if (groupExpr is ColumnExpression)
				return null;
			foreach (var column in select.Columns)
			{
				if (!string.IsNullOrEmpty(column.Name) && DbExpressionComparer.AreEqual(column.Expression, groupExpr))
					return column.Name;
			}
			return null;
		}

		protected override void WriteColumns(ReadOnlyCollection<ColumnDeclaration> columns)
		{
			if (columns.Count > 0)
			{
				for (int i = 0, n = columns.Count; i < n; i++)
				{
					ColumnDeclaration column = columns[i];
					if (i > 0)
					{
						this.Write(", ");
					}
					ColumnExpression c = this.VisitValue(column.Expression) as ColumnExpression;
					if (!string.IsNullOrEmpty(column.Name) && (c == null || c.Name != column.Name))
					{
						this.Write(" ");
						this.WriteAsColumnName(column.Name);
					}
				}
			}
			else
			{
				// Advantage SQL doesn't understand NULL in EXISTS subqueries
				// Use 1 instead (or any non-null constant)
				this.Write("1 ");
				if (this.IsNested)
				{
					this.WriteAsColumnName("tmp");
					this.Write(" ");
				}
			}
		}
	}
}

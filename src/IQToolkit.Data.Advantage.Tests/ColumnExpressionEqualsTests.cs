using System.Linq.Expressions;
using IQToolkit.Data.Common;
using Xunit;

namespace IQToolkit.Data.Advantage.Tests
{
    /// <summary>
    /// <see cref="ColumnExpression.Equals(ColumnExpression)"/> threw NullReferenceException when compared with null or with
    /// an expression that is not a column: ColumnProjector compares both kinds, which crashed WS location and article reads.
    /// </summary>
    public class ColumnExpressionEqualsTests
    {
        private static ColumnExpression Column(TableAlias alias, string name)
        {
            var queryType = new AdvantageLanguage().TypeSystem.GetColumnType(typeof(string));
            return new ColumnExpression(typeof(string), queryType, alias, name);
        }

        [Fact]
        public void Equals_Null_IsFalse()
        {
            var column = Column(new TableAlias(), "CODE");

            Assert.False(column.Equals((ColumnExpression)null));
            Assert.False(column.Equals((object)null));
        }

        [Fact]
        public void Equals_NonColumnExpression_IsFalse()
        {
            var column = Column(new TableAlias(), "CODE");

            Assert.False(column.Equals((object)Expression.Constant("CODE")));
        }

        [Fact]
        public void Equals_SameAliasAndName_IsTrue()
        {
            var alias = new TableAlias();

            Assert.True(Column(alias, "CODE").Equals((object)Column(alias, "CODE")));
            Assert.False(Column(alias, "CODE").Equals(Column(new TableAlias(), "CODE")));
            Assert.False(Column(alias, "CODE").Equals(Column(alias, "LIBELLE")));
        }
    }
}

using System;
using IQToolkit.Data.Mapping;

namespace IQToolkit.Data.Advantage
{
	/// <summary>
	/// Maps an <c>int</c> property on the record number of the row, written <c>RECNO(alias)</c>: the key of a table whose
	/// rows have no unique field, and what Visual Objects and X# open a record by. Read-only, so never written.
	/// Prefer it to a property mapped on ADS's ROWID. ROWID is base 64 text, and where ADS compares text without regard to
	/// case (the collation of a site without an ADS server) a third of the rows only have a ROWID of their own.
	/// </summary>
	/// <example>
	/// <code>
	/// [RecordNumber]
	/// public int RecordNumber { get; set; }
	/// </code>
	/// </example>
	[AttributeUsage(AttributeTargets.Property, AllowMultiple = false)]
	public class RecordNumberAttribute : ColumnAttribute
	{
		/// <summary>No DBF field can have this name.</summary>
		internal const string ColumnName = "RECNO()";

		public RecordNumberAttribute()
		{
			this.Name = ColumnName;
			this.IsReadOnly = true;
			this.IsComputed = true;
		}
	}
}

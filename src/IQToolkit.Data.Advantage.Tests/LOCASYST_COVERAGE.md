# What Locasyst asks of IQToolkit, and what these tests cover

State on 2026-12-31, IQToolkit.Data.Advantage 1.0.22, LocasystXSharp master `5aaf1e29`.

The rule: the tests hold everything we know works, on a small data set made for it, so that a change in IQToolkit
cannot break it unnoticed. A fault found at a customer's is fixed, then added here as a row and a test.

- `Culprits.cs`: 13 small tables shaped like Locasyst's (codes, articles, dated prices, clients, contacts, rentals,
  history, lines, quotes, deliveries, invoices, repairs, payments), about 70 rows, each there for a reason: an accent,
  a code that starts another, a blank where a value is expected, a `_`, a number at the edge of its column. Mapping,
  connection options, table paths and indexes are Locasyst's.
- `LocasystDataTypeTests`, `LocasystQueryTests`, `LocasystWriteTests`: 35 tests, each copied from the place in
  LocasystXSharp its comment names.
- `Culprits.AddWrongData` adds what a customer's tables sometimes hold and should not: a client, article, contact or
  rental id stored twice, a code stored twice under its type, an article without a code. `LocasystWrongDataTests`
  (9 tests) hold what Locasyst does with them. Apart from the other rows, so that the tests on clean data keep theirs.
- `test-ads-servers.ps1` runs the whole suite on every ADS of the machine: servers 10.10, 11.10 and 12, and Local
  Server 10.10, 11.10 and 12.

How the list below was made: three read-throughs of LocasystXSharp (`PCSLib.Data`, `PCSLib`, `WebServices` +
`ConformiteApp`) listed what each asks of IQToolkit; each item was then searched for in the tests.

## Covered

- The lists' mechanics: count, first page, key pages, rows by key, sort on a lookup, filter popup values, group rows,
  `EXISTS` columns, labels computed by `CASE` (GridQueryPatternTests, SortedLookupTests, FirstValueLookupTests,
  NumericOrderByTests).
- Date + hour fields and date-time in one text column: read, filter, sort, group, write, check on the stamp.
- Record number as key, on ADS 12 and in the form ADS 10 and 11 need.
- Associations: filtered, blank keys, two-column keys, collections, first copy of a code stored twice.
- Accent search without ICU data, duplicate-key guard, progress and cancel, failed-query event.

Added on 2026-12-31 (Locasyst*Tests):

| What | Test |
|---|---|
| Logical columns: read, bare, negated, `= False`, in a projection | `Logical_IsReadAndFiltered` |
| `Numeric` of every width → `double`, `short`, `int`, `long`, `sbyte`; filters, sort, `MAX` with casts | `Numeric_*` |
| Insert and whole-row update with every type, memo of two lines | `Insert_ThenUpdate_WriteEveryType` |
| Memos read and tested for being empty | `Memo_IsReadAndTestedForBeingEmpty` |
| One-character enums: read, compared, in a label, `b` / `B` told apart, written | `Enum_*` |
| A path per table, one of them in another folder; read and write | `TablePaths_*` |
| Ten filtered associations to the codes on one entity | `TenAssociationsToTheCodes_*` |
| A `Char(3)` joined to a `Char(10)` | `Association_BetweenColumnsOfDifferentWidths_Joins` |
| The duplicate check the client, article and invoice lists run at opening | `DuplicateCheck_OfAListAtOpening` |
| "Non vue": `Any` holding a `!Any`, two aliases of one table, `CompareTo` between columns | `History_OldestRowOfARental_NotSeen` |
| `CompareTo("") > 0` | `CompareTo_LeavesOutBlankNumbers` |
| `Contains` on another query (IN on a sub-select) | `Contacts_OfTheClientsIFollow` |
| Status of the last delivery: `MAX` of a `CASE` under a nested `MAX` | `DeliveryStatus_OfTheLastDelivery` |
| Price in force: `Any ? Where(date == nested Max).Max : field`, with an accent twin | `RentalPrice_InForceToday` |
| A join inside a row's sub-select | `InvoiceClient_ReadThroughAJoin` |
| `_` in `Contains` standing for any character (find panel) | `Contains_TakesAnUnderscoreForAnyCharacter` |
| `IndexOf("__") == 8`, and the payment list's opening filter | `IndexOf_FindsUnderscoresAtTheirPlace` |
| Four prices read as an array | `Prices_ReadAsAnArray` |
| Web services: count of the sorted query, projection, page; no sort asked | `WebServicePage_*` |
| Web services: `&`, a no-break space, the availability query in its order | `WebService_*` |
| The log wording Locasyst reads its timings from | `Log_KeepsTheWordingLocasystReads` |
| Client delete: stamp, contacts, client, in one transaction; `DUP` beside `DUPONT` | `ClientDelete_*` |
| A transaction that throws; one that reads what it wrote | `Transaction_*` |
| Two-column key (text + date): whole row updated and inserted | `TwoColumnKey_*` |
| `InsertOrUpdate` by a text key | `InsertOrUpdate_ByATextKey` |
| `UpdatePartial` with values built from constants; a line emptied column by column | `UpdatePartial_*`, `Line_*` |
| A row without a key found by four columns | `HistoryRow_FoundByFourColumns_IsRewritten` |
| Save only if unchanged since read: on date + hour, or on an empty date | `Client_SavedOnlyIfUnchangedSinceItWasRead` |
| A row another user holds fails with ADS's lock error 5035 | `LockedRow_FailsWithTheLockError` |

On wrong data (LocasystWrongDataTests):

| What | Test |
|---|---|
| A code stored twice: the duplicate check says so, the list keyed on the record number shows both rows, each once | `DoubledCode_TheListKeysOnTheRecordNumber_AndShowsBothRows` |
| Keyed on the code, the grid's guard stops the query at the second row; same for a rental number stored twice | `DoubledCode_KeyedOnTheCode_StopsTheQuery`, `DoubledRentalNumber_*` |
| A rental whose client is stored twice stays one row, with the first client's name (lookup and association) | `DoubledClient_ARentalStaysOneRow_WithTheFirstClientsName` |
| A code stored twice under its type: one row per article, the first label | `DoubledCodeInTheCodeTable_*` |
| A client stored twice does not double its contacts | `DoubledClient_DoesNotDoubleItsContacts` |
| A partial update by a doubled code reports two rows, which the web services refuse | `Write_ByADoubledCode_ReportsTwoRows` |
| By record number and code, only that row is changed and deleted | `Write_ByRecordNumberAndCode_TouchesThatRowOnly` |
| `Single` on a doubled rental number fails, it does not take one of the two | `ReadingTheRentalOfADoubledNumber_Fails` |

## Faults found while writing them

Locasyst hits none of the first three today; each is one edit away. The fourth needs an id stored twice.

1. **`HasValue` as the first condition of a list is refused by ADS** (7200 / 2115, every ADS): `Where(x => x.Status.HasValue
   && x.Code == code)` is written `((… IS NOT NULL) <> 0 AND …)`. With another condition before it, as in the web
   services' availability query, it works. Putting the conditions in another order breaks that query at run time.
   `NullableValueTests` has had a skipped test on it.
2. **An enum value that is not ASCII, compared in SQL, fails on Local Server** (7200 / 1500, no Unicode files):
   `d.TypeLigne == TypeLigne.VenteValorisee` (`'Ð'`). Texts get a `CAST` that avoids it, enum values do not. Locasyst
   compares that value in memory only.
3. **Local Server has no transactions** (SAP: `BeginTransaction`, `Commit` and `Rollback` do nothing there). The
   client list's delete writes who deleted, then deletes contacts, addresses and client: at a site without an ADS
   server, a failure in the middle keeps what was done before it. ADS's own limit, pinned by
   `Transaction_ThatThrows_LeavesNothingWritten_OnAServer`.
4. **A whole-row write on an id stored twice changes both rows** (seen on Local Server and on the server, not pinned
   by a test): `Update(entity)` rewrites the two rows with the same content, `InsertOrUpdate` too, `Delete(entity)`
   deletes both; each returns 2. The web services do not look at that count where they write a whole row
   (`CommonController`: a dated price, a client created or replaced, a contact, an address): a contact stored twice
   and changed through the API ends as two identical rows. Their partial updates do check it.

## Still without a test

- **What other libraries build at run time.** The tests write by hand the expressions DevExpress is expected to send;
  none goes through DevExpress, Gridify (web-service filters and sorts) or Mapster (web-service projections, nested
  objects, collections). To copy one exactly its expression has to be logged from a run first.
- **`EndsWith`, `ToLower`**: reachable from the grid's filter and from the web services' filters, never seen working.
- **Files as VO and X# write them**: indexes in Windows order, OEM-flagged tables, memo files with 32-byte blocks. The
  Culprits tables are created by ADS. A table that poses a problem at a customer's goes in as a file.
- **18 skipped tests**, each with its reason in the source: 11 on date + hour fields under GROUP BY, ORDER BY or
  aggregates, 3 on GROUP BY year or month, 3 on conditionals dropped from the SELECT, 1 on `HasValue` (fault 1 above).

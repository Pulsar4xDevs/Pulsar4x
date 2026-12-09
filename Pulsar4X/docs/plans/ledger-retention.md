# Ledger row merging and retention (proposal)

Status: proposal only, 2026-12-09. No code. Nothing here is built until Jon answers the questions at the end.

## The problem

A faction's `Ledger` (`GameEngine/Factions/Ledger.cs`, `FactionInfoDB.Money`) keeps every `Transaction` for the whole
game, and the save stores the full list. Only `Trade` rows are merged today: same day, same description (item and
counterparty), same direction, with `Count` holding how many fills were summed. Every other category adds a row per
call. The monthly bills (Research, Wages, StaffWages, Tax) are already one row a month, but Charter, CrewTransfer,
Construction and any future per-event categories are not merged, and Trade still grows by one row per item, per
counterparty, per direction, per day.

Each `ProjectFaction` copies, sorts and sends the whole list (`GetAllTransactions`, then one `LedgerEntrySnapshot`
per row), and it reads the list a second time for the last wages date. A game a few decades long with a busy market
sends tens of thousands of rows on every faction push. The client's Ledger window (`LedgerTree`, Sankey) folds them
into year, month and category totals, and the rows themselves are wanted only for recent months.

## Proposal

### 1. Merge key (all categories)

Merge a new row into an existing row when all of these match:

- **Day** (`Date.Date`). The row keeps the first time of day, as Trade does now.
- **Category.**
- **Description**, ordinal. Callers already put the item and counterparty in it; no new field.
- **Direction** (income or expense), so a day's sales and purchases of one good stay separate rows.

`Count` adds up as now. This is the Trade rule extended to every category, so it needs no new save field.
`InitialInvestment` stays unmerged (one row, the start).

Code or tests that count rows today would see merged rows instead and must count by `Count`. Question 1 asks whether some categories must stay row-per-event.

### 2. Retention: 90 days of rows, then summed tiers

Rows newer than **90 game days** stay as they are. Older ones are folded once a game month, on the 1st (when the
monthly bills already run), by the same lock that guards writes:

| Age | Kept as |
|---|---|
| 0-90 days | every merged row (section 1) |
| 90 days - 2 years | one row per **month x category x description x direction**, dated the 1st of that month, `Count` summed |
| over 2 years | one row per **year x category x direction**, dated 1 January, description "<category> (summary)", `Count` summed |

The fold is pure and order-free: group, sum the decimal amounts, sum the counts. `_currentFunds` is not touched, so
funds and every total (`GetNetTotal`, `GetTotalsByCategory`, monthly and yearly totals) give exactly the same numbers
before and after a fold, except that a month's per-day split and an old year's per-description split are gone. A
summary row gets a flag (`IsSummary`, `[JsonProperty]`, false on old saves) so the client can draw it differently.
A monthly summary row is folded once more when it passes 2 years; a yearly row is never folded again.

Old saves: the first monthly fold after loading folds the old rows once. No migration code beyond that.

### 3. Api paging

`FactionSnapshot.Transactions` keeps the last 90 days of rows only (the recent ledger the window lists row by row),
plus a new `LedgerTotals` list: one entry per month x category x direction for the whole game (from the rows and the
summary rows), which is what `LedgerTree` and the Sankey actually draw. Both are small.

Older detail comes from a request, not the push:

- `LedgerPageRequest(FactionId, From, To, Category?, PageSize, PageToken?)` returns `LedgerPage(Rows, NextPageToken?)`,
  newest first. `PageToken` is the date and index of the last row sent, so pages are stable while new rows arrive at
  the top. Page size default 200, max 1000.
- The Ledger window asks for a page when the player opens a month older than 90 days. A month that has been folded
  shows its summary rows (marked "summarised") rather than per-day rows.

The projector's second pass for the last wages date reads the recent rows only (wages are billed monthly, so they are
always in the last 90 days).

## What stays the same

- Ledger maths: decimals, the lock, snapshots for readers.
- Every caller of `AddTransaction`/`AddIncome`/`AddExpense`: unchanged signatures.
- Valuation, appraisal and pricing: they do not read old ledger rows (to be checked before building; see question 7).

## Tests it would need (when built)

- Merge: two same-day, same-description, same-direction rows of each category become one with `Count` 2; different
  direction, day or description stay apart; `InitialInvestment` never merges.
- Fold: funds and every total method give the same result before and after a fold, for a ledger spanning 3 years.
- Fold is idempotent: folding twice equals folding once.
- Save/load: an old save without `IsSummary` loads, folds once, and keeps its funds.
- Paging: pages cover a range with no row twice or missing while new rows are added between page requests.

## Questions for Jon

1. Merge every category on the same key (day, category, description, direction)? Or keep some row-per-event (for
   example Charter or CrewTransfer, which are rare and may be worth seeing one by one)? **Default:** merge all except
   `InitialInvestment`.
2. Is 90 days the right window for full rows? **Default:** 90 days, a game setting so Tweaker can move it.
3. Tiers: monthly summaries to 2 years, then yearly? Or monthly forever (12 rows a year per category and description
   is small already)? **Default:** monthly to 2 years, then yearly per category and direction.
4. Should old yearly summaries keep the description split for Trade (which good, which partner), at some cost in rows?
   **Default:** no; the per-good split stays only in the monthly tier.
5. Fold on the 1st with the monthly bills, or on save only? **Default:** on the 1st, so a long game's memory stays
   flat too.
6. Paging: is a request per older month acceptable for the Ledger window, or should the push carry all monthly totals
   and rows only for the current and previous month? **Default:** push 90 days of rows plus all monthly totals; page
   for older rows.
7. Does anything (appraisal, NPC planners, events, reports) read old individual ledger rows? If so, should it read
   the totals instead? **Default:** check every `GetAllTransactions`/`GetTransactionsBy*` caller before building; tests
   that count rows are updated to count by `Count`.
8. Should NPC factions' ledgers keep fewer full-row days (for example 30) since nobody reads them row by row?
   **Default:** same rule for all factions.

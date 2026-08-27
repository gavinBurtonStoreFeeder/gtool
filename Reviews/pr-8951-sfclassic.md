# PR #8951 -- AB#118745 Fix order line split double-submit corrupting parent order totals

**Author:** Darron-SF
**Repo:** StoreFeeder/sfclassic
**URL:** https://github.com/StoreFeeder/sfclassic/pull/8951
**Files changed:** 5 (OrderWorker.cs, OrderSplitLinesTests.cs, StoreFeeder.UnitTests.csproj, EditOrder.aspx, EditOrder.aspx.cs)

## Background context

Re-review after Gavin's changes-requested review on 2026-07-20. Gavin flagged the use of `ArgumentException` for control flow and asked for the Result pattern. The author has now adopted `Result<Guid>` for `SplitLinesToNewOrder` and `Result` for `ValidateSplitQuantities`, with `UserMessage.HandleResult` in the page code.

Additionally since the first review:
- `TransactionScope(Serializable)` wraps the read-check-move sequence, addressing Copilot's race condition concern.
- Client-side `OnClientClick` now runs `Page_ClientValidate()` before setting the double-submit flag, addressing Copilot's validation-ordering concern.
- 5 unit tests cover `GetLinesToSplit` (order scoping, already-moved exclusion, empty request) and `ValidateSplitQuantities` (over-quantity, valid quantities).

The fix is well-structured: server-side Result pattern for expected failures, `TransactionScope(Serializable)` for the TOCTOU race, client-side guard as belt-and-braces. Megasearch HTTP call correctly runs outside the transaction scope.

All previous review feedback appears addressed.

---

## Proposed GitHub review

Appears correct and safe to merge.

**Already reported:**
- @Copilot flagged the TOCTOU race on the line lookup -- agree, now addressed with `TransactionScope(Serializable)`
- @Copilot flagged the client-side validation ordering -- agree, now addressed with `Page_ClientValidate()` before the flag
- @gavinBurtonStoreFeeder flagged exceptions for control flow -- agree, now addressed with the Result pattern

-- Gavin, via Claude Code

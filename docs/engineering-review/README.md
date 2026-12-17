# Platform engineering review

[Confirmed findings](findings.md) · [Investigations](investigations.md) · [Coverage](coverage.md) · [Resolved](findings.md#resolved-on-main) · [Design proposals](../proposals/README.md)

Use this guide to decide **what to fix, what to verify and what to design**.
The `docs/engineering-review/` directory on the
[repository's main branch](https://github.com/ChessRealms/Platform/tree/main)
is the shared record for investigations. Start from the latest `main`, link
the relevant entry and cite code or tests at the exact commit examined.
Local audit notes can supply historical context. Verify their claims against
the repository and record the result here so others can reproduce it.

The initial review covered [1319d78](https://github.com/ChessRealms/Platform/tree/1319d78420ab8b434aad09a64588448dd31d81c4).
The findings were reconciled against [ddd424d](https://github.com/ChessRealms/Platform/tree/ddd424dbe68a75f238a3ce66c32883acbc448d15)
on 15 December 2026. Later changes need a new comparison.

## Where to start

| Work | Next useful outcome |
| --- | --- |
| Fix or test existing behavior | [Mail dispatch isolation](findings.md#mail-dispatch) is verified. Follow the [delivery implementation map](../proposals/identity-email-delivery.md#implementation-map) for [SMTP transaction scope](findings.md#smtp-runs-inside-the-delivery-transaction). [Board accessibility](findings.md#legal-move-hints) can proceed independently. [Automatic draws](findings.md#automatic-draws) need explicit regression cases. |
| Resolve an uncertainty | Start with [privacy and session recovery](investigations.md#accounts-and-privacy). For game starts, settle the [seat release rule](investigations.md#seat-release) before changing a transaction. |
| Evaluate a larger change | Measure [queue contention](investigations.md#queue-contention) and [move latency](move-latency.md) separately. Use those results to compare the [matching](../proposals/account-matchmaking.md) and [live game](../proposals/live-game-state.md) designs. |
| Resume the full review | Pick an unanswered check in the [coverage map](coverage.md), then record the evidence and decision. |

This order reflects risk and dependencies. [Issues](https://github.com/ChessRealms/Platform/issues)
and the GitHub Project own scheduling and delivery.

## How a question becomes a finding

1. **Investigate.** Write the question, what is already known, the smallest
   check that could settle it and what would change the decision. Link the source
   rule and any existing tests. Record an explicit blocker if the check cannot run.
2. **Record the result once.** If confirmed, move the evidence and impact to
   [findings](findings.md). If ruled out, keep the negative result and its scope
   with the [coverage evidence](coverage.md). Leave a link at the old
   location when another page refers to it. An undecided rule belongs in the
   [specification](../product-specification.md) or a proposal.
3. **Verify the change.** Keep a finding open while its PR is pending. After
   merge, check the relevant behavior on `main`, update the affected contract
   or feature row, then move the entry to the review record with the PR and test.
4. **Revisit on change.** Compare the last reviewed commit with the new one.
   Recheck affected callers, recovery paths and related docs before advancing
   their review point. Keep unrelated evidence tied to its original revision.

A useful entry fits this outline. Use a descriptive heading and keep old
identifiers only where they connect earlier reports.

> - **Question or observation** · Who is affected and under what conditions?
> - **Evidence** · Commit, source or test, result and limits of the evidence.
> - **Next step** · Smallest check, expected outcome and decision it enables.
> - **Follow-up** · Link any issue, design or merged fix.

Use synthetic examples. Keep sensitive evidence and disclosure details out of
this public record. See the [documentation guide](../README.md) for where to
record each kind of change.

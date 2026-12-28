---
target: web pages and native till
total_score: 28
max_score: 40
na_heuristics:
p0_count: 1
p1_count: 1
target_identity: "file:/root/work/Shopper/shopper/v2/src/Shopper.Web/src"
timestamp: 2026-12-28T16-47-47Z
slug: src-shopper-web-src
---

⚠️ DEGRADED: single-context (no sub-agents, by the standing rule for Shopper day work)

# Critique round 2: web pages and native till

| #   | Heuristic                       | Score     |
| --- | ------------------------------- | --------- |
| 1   | Visibility of system status     | 3         |
| 2   | Match with the real world       | 3         |
| 3   | User control and freedom        | 3         |
| 4   | Consistency and standards       | 3         |
| 5   | Error prevention                | 2         |
| 6   | Recognition over recall         | 3         |
| 7   | Flexibility and efficiency      | 3         |
| 8   | Aesthetic and minimalist design | 3         |
| 9   | Error recovery                  | 2         |
| 10  | Help and documentation          | 3         |
|     | **Total**                       | **28/40** |

P0: goods sold by weight could not be paid by card (34.608 owed, 34.61 on the terminal). Fixed in the shared rule, with a test on each checkout.
P1: empty card fields answered with the browser's own bubble. P2: the scan box did not show it was listening on the till; 'GH₵ 0.00' was the biggest thing on an exact sale; the menu lost its place on a new receipt; words differed between the two checkouts; a wrapped menu at 768 px.
All fixed.

Detector: 0 findings in source.

Questions skipped: three rounds with fixes were already asked for.

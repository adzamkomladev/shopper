# Day 1 evidence

28 December 2026. Linux x64, NativeAOT, Runwick 0.4.1 from NuGet. "Published" means the files a shop installs.

| Test | Claim | Result | Where |
| --- | --- | --- | --- |
| T01 | Published apps start with no developer tools | **Pass on Linux.** The till ran with an empty environment, no child process and no listening port. On Windows Server, CI published it and the file started | `PublishedTillTests`, `v2.yml` |
| T02 | The same trading day gives identical records | **Pass.** v1's golden day matches sale by sale: tax, receipt, content hash, postings | `GoldenDayTests` |
| T03 | Nobody does what their role does not allow | **Pass** | `AuthorityTests`, `DoorTests` |
| T04 | A v1 till opens in v2 as the same till | **Pass on a profile made by v1's code.** Twice gives the same result, and a failed takeover leaves v1 usable. Not tried on a profile from a real shop | `OlderTillTests` |
| T05 | An offline cash sale survives a forced exit | **Pass, published.** `kill -9` after the sale, then one sale, one stock movement and one balanced entry | `PublishedTillTests`, `PowerLossTests` |
| T21 | One process serves pages, API, SignalR, a Runwick job and a workflow that resumes | **Pass, published.** The box was killed while a scheduled price waited. The price began on time, once | `OneProcessTests` |

To check that the tests can fail, three rules were broken in a copy: the card amount, a tax and the repeat check. 29 tests
in four suites failed.

## Not verified

- **Hardware**: no receipt printer, cash drawer, scanner or scale was connected. Printing is not built; the till shows the
  receipt on screen, and the browser prints with its own dialog.
- **A real Windows till**: CI starts the published file on Windows Server. Nobody has used it on a shop's computer.
- **A second box release**: upgrading a running v2 box is untested.

## Not built yet

| Missing | What happens instead |
| --- | --- |
| Customers, credit, loyalty, approved discounts | A v1 till that holds such a sale keeps it, unsent, and says so |
| Mobile money | Both checkouts take cash and card |
| Hold and resume, refunds | Not offered |
| Selling after a session expires with no network | The cashier must reach the box to sign in |

## Defects the evidence found

1. Goods sold by weight could not be paid by card: 34.608 was owed and the terminal took 34.61. Both checkouts now settle the
   figure they show. The books keep 34.608, as v1 does.
2. A till could not join a box over HTTPS. Caddy signs through an intermediate certificate, which the pinning ignored.
3. One press of F5 finished a sale on the till. It now goes to the money first.
4. The box failed to start on a computer out of file watchers. It no longer watches its settings.
5. Someone limited to another branch could open a selling session in a browser. The sale itself was already refused.

## Measurements

| | Box | Till |
| --- | --- | --- |
| Native file | 36.6 MB | 16.2 MB |
| Container image | 75 MB | |
| Memory after start | 68 MB | 197 MB, drawing in software |

A clean publish of the box took 89 s. The first slice was committed at 16:34 and the published tests passed at 18:09. Human,
build, review and rework time were not recorded separately, as the plan asks. That starts with Day 2.

## Interface review

Three rounds of the Impeccable critique over the web pages and the till, fixing after each: 27, 28, then 31 of 40. One reviewer
did both halves of each round, so read the scores as a direction. The detector found nothing in the source or on four live
pages. Reports are in `.impeccable/critique`.

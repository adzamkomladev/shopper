# Running the conditional v2 tests

On a fresh checkout run `vp install` at the repository root. Start in `v2/` after the
[Release build and database setup](../../README.md#test). Use a clean shell
with no merchant configuration or provider credentials. Keep the same disposable PostgreSQL instance
throughout. The examples below use Bash on Linux, the repository's Playwright installation and a private
temporary directory. Run each group separately. The pinned box enforces a licence even on a new shop.

```bash
lab=$(mktemp -d)
tests="$PWD/tests/bin/Release/net10.0/Shopper.Tests.dll"
playwright="$PWD/../node_modules/.bin/playwright"
```

Check each result for the expected test names. `-failSkips` makes a missing prerequisite fail the selected
group. Count a case once by its full name including theory arguments when combining results.

## Native customer display

The Linux tests start `/usr/bin/Xvfb` and use `libXrandr.so.2` to exercise single and extended displays.
Use the Release till host from the test build. To check explicitly that both cases ran, use

```bash
dotnet "$tests" -failSkips -class '*CustomerScreenExtendedX11Tests'
```

## Chromium with isolated services

Install Chromium with `"$playwright" install chromium`. The six browser tests provision their own shops.
One runs the hosted owner and operator flows. The other five handle workbook upload, payment refunds,
identity checks and business verification with and without private storage. A plain demo shop lacks
the provider responses and storage settings these tests need.

```bash
SHOPPER_PLAYWRIGHT="$playwright" dotnet "$tests" -parallelMode none -failSkips -class '*BrowserTests'
```

## Browser tests against demo shops

Use an empty disposable database for each of the two groups below. These tests change prices, make sales,
issue refunds and change customer balances. In a separate shell set `SHOPPER_DATABASE` to the full Npgsql
connection string for that database and `SHOPPER_LINK_SECRET` to a disposable secret of at least 32
characters. Leave `SHOPPER_WEB_URL` unset. These demo cases need no external providers. Point the
endpoints at an unused loopback port and start the server from `v2/`.

```bash
export SHOPPER_PAYSTACK_ADDRESS=http://127.0.0.1:1/ SHOPPER_EMAIL_ADDRESS=http://127.0.0.1:1/
export SHOPPER_SMS_ADDRESS=http://127.0.0.1:1/ SHOPPER_TURNSTILE_ADDRESS=http://127.0.0.1:1/
box="$PWD/src/apps/rose/bin/Release/net10.0/shopper"
"$box" demo online
"$box" --urls http://127.0.0.1:5180
```

In the test shell select the ordinary demo cases. The five service-backed specs above and two below
run separately. Run from `v2/` so the export test can find the v1 archive verifier through `vpx`.

```bash
mapfile -t specs < <(find tests/apps/iris/browser -name '*.spec.ts' | sort |
  grep -Ev '/management/(identity|kyb|kybstorage|workbook|paymentrefund|tiers|customeraccess)\.spec\.ts$')
SHOPPER_IRIS_URL=http://127.0.0.1:5180 "$playwright" test -c tests/apps/iris/browser "${specs[@]}" --workers=1
```

For the storefront tests, restart Rose on port 5186 to keep the worker running. Start Aster against the same database. It renders in process. Run the tests in a separate shell.

```bash
src/apps/aster/bin/Release/net10.0/aster --urls http://127.0.0.1:5180
"$playwright" test -c tests/apps/aster/browser --workers=1
```

Stop the servers. Seed a second empty demo database as above. Before signing in, run this SQL **only
in the second disposable database** to restrict Yaw to one branch. Check that it inserts one row.

```sql
INSERT INTO member_branch (org_id, member_id, branch_id)
SELECT m.org_id, m.id, b.id
FROM member m
JOIN "user" u ON u.id = m.user_id AND u.org_id = m.org_id
JOIN branch b ON b.org_id = m.org_id
WHERE u.email = 'yaw@makola.test'
ORDER BY b.id LIMIT 1;
```

With the second server on port 5180, run the branch permissions and loyalty tier scenarios.

```bash
SHOPPER_DISPOSABLE_MANAGEMENT_FIXTURE=1 SHOPPER_BRANCH_MANAGER_FIXTURE=1 \
  "$playwright" test -c tests/apps/iris/browser management/customeraccess.spec.ts management/tiers.spec.ts --workers=1
```

## Published till and Linux rollback

Use the NativeAOT build prerequisites and an earlier Linux box with its matching web assets. Set
`SHOPPER_PREVIOUS_BOX` to that executable's absolute path. Keep the current box unpinned.
The test till needs `CushtyDevTools=true` to run `--headless` scripts. Keep that build in the
temporary directory and omit the flag when publishing for shops.

```bash
dotnet publish src/apps/rose -c Release -r linux-x64 -o "$lab/box"
dotnet publish src/apps/lily -c Release -r linux-x64 -p:CushtyDevTools=true --artifacts-path "$lab/testbuild" -o "$lab/till"
SHOPPER_BOX="$lab/box/shopper" SHOPPER_TILL="$lab/till/shopper-till" \
  SHOPPER_PREVIOUS_BOX="${SHOPPER_PREVIOUS_BOX:?previous Linux box required}" \
  dotnet "$tests" -parallelMode none -failSkips -class '*PublishedTillTests' -class '*ShopRestartTests'
```

The restart class also repeats the power-cut case. Record both binary versions. Rolling back to a build
from a previous commit exercises the local swap but cannot certify a particular shipped release.

## Signed standalone licences

Generate disposable machine states with the retained v1 signer. Supply the public key only to the
separate publish step. Keep the private key local to the test fixture and out of logs and archives.

```bash
fixtures="$lab/fixtures"
(cd .. && vpx tests/support/licence/v2fixtures.ts "$fixtures")
SHOPPER_LICENCE_ISSUER="$(cat "$fixtures/issuer.pub")" \
  dotnet publish src/apps/rose -c Release -r linux-x64 -o "$lab/pinned"
SHOPPER_BOX="$lab/pinned/shopper" SHOPPER_LICENCE_CLI_BOX="$lab/pinned/shopper" \
  SHOPPER_LICENCE_TESTS=1 SHOPPER_LICENCE_FIXTURES="$fixtures" \
  SHOPPER_LICENCE_TEST_KEY="$fixtures/issuer.private" \
  SHOPPER_LICENCE_COMMAND_FIXTURE="$PWD/../tests/support/licence/v2command.ts" \
  dotnet "$tests" -parallelMode none -failSkips -class '*LicenceSetupTests' \
    -class '*LicenceEnforcementTests' -class '*LicenceFileEnforcementTests' -class '*LicenceCommandTests'
```

See [protocol compatibility](local.md#repeating-installation-and-compatibility-checks) for the separate
check-in, confirmation and relay checks. Dispose of the temporary directory after the run.

## Windows printers

The [Windows workflow](../../../.github/workflows/v2printer.yml) runs when its file changes on
`feat/v2`. [Run 52956082821](https://github.com/adzamkomladev/shopper/actions/runs/52956082821)
passed both cases with skips treated as failures. The `v2-windows-printer` artifact contains
`enumeration.xml`, `page.xml` and `shopper-printer.raw`. The queue wrote the 89-byte page to a file.
The checks cover Windows enumeration, invalid connections, raw printing and the final cut command.

For a physical check, set either `SHOPPER_PRINTER` to the intended Windows queue or `SHOPPER_COM`
to the connected port at 115200 baud. Run
`dotnet run -c Release --project tests -- -failSkips -class "*WindowsPrinterTests"`
on Windows and inspect the 80 mm paper, text and cut.

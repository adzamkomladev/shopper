# Lily

Runs the native till, including offline checkout.

Follow `Program.cs` into `Till.cs`. Selling and returns use Domain rules. Storage keeps pending work in encrypted SQLite. The Sync client delivers it to Aster when the connection returns.

Run `dotnet run --project src/apps/lily` from `v2/` and use the enrolment code from **Tills**. Set `SHOPPER_TILL_HOME` to isolate a second register. Releases ship as `shopper-till`.

[Integration tests](../../../tests/apps/lily) · [Setup and test commands](../../../README.md#develop)

# Lily

Lily runs the CushtyUI desktop app for tills and shop managers.

Follow `Program.cs` into `Till.cs`. Selling and returns use Domain rules. Encrypted SQLite keeps pending
work while offline. The Sync client delivers it to Rose or Poppy when the connection returns.

Run `dotnet run --project src/apps/lily` from `v2/`. On the setup screen, enter the address and code
shown in **Tills**. For a self-hosted shop, use the box address such as `https://shop.local`. For an online
shop, use the full API address including the shop code, such as `https://api.example.com/shop/makola`.
The hosted address uses the operating system’s certificate trust.

Set `SHOPPER_TILL_HOME` to isolate a second register. Releases ship as `shopper-till`.

[Integration tests](../../../tests/apps/lily) · [Setup and test commands](../../../README.md#develop)

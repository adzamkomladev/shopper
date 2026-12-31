# Rose

Self-hosted NativeAOT API with embedded Runwick and SignalR.

Rose ships as `shopper`. It owns local setup, licensing, the register API, the live hub and the worker. It also serves the packaged Iris client for existing local browser checkout and shop management. It has no marketplace or platform console.

Build [the Iris client](../iris/README.md) first. From `v2/`, run `dotnet publish src/apps/rose -c Release -r linux-x64 -o out/box`. Keep the published assets with the executable. Follow [first owner setup](../../../docs/day4/local.md) on a new installation. A local database belongs to this installation alone.

[Integration tests](../../../tests/apps/rose) · [Run locally](../../../README.md#develop)

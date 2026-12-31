# Iris

Runs the shop server and serves Aster.

Start with `Program.cs`. Register endpoints live in `Registers/`, Inertia responses in `Pages/` and SignalR connections in `Live/`. Hand business decisions to Application. The Runwick worker runs in this process.

Build Aster first. From `v2/`, run `(cd src/apps/iris && dotnet run -- --urls http://127.0.0.1:5180)`. Releases ship as `shopper`.

[Integration tests](../../../tests/apps/iris) · [Setup and test commands](../../../README.md#develop)

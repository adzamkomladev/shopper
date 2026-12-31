# Sync

Connects Lily to Rose or to Poppy and Violet over HTTP and SignalR.

Use `ShopClient.cs` and its feature files for requests, `LiveConnection.cs` for live updates and `ServerTrust.cs` for certificate trust. Contracts defines the messages.

Keep pending work and local storage in Lily. Verify server trust here and offline replay through the till tests.

[Integration tests](../../../tests/lib/sync) · [Setup and test commands](../../../README.md#develop)

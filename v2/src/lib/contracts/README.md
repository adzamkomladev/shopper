# Contracts

Defines the data exchanged by Lily and the Rose and Poppy APIs.

Start with `Sync.cs` for protocol negotiation and `ContractsJson.cs` for source-generated serialization. Keep transport and database access in their owning projects.

Check compatibility with a register that has pending offline work before changing a payload.

[Integration tests](../../../tests/lib/contracts) · [Setup and test commands](../../../README.md#develop)

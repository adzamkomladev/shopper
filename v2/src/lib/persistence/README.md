# Persistence

Owns PostgreSQL schema history, transactions and audit storage.

Start at `Migrator.cs` for database upgrades and `Commands/` for the write path. SQL files under `Migrations/` are embedded in Persistence.

Add a forward-only migration with a new filename. Verify both an empty shop and an upgrade from a recorded v1 database.

[Integration tests](../../../tests/lib/persistence) · [Setup and test commands](../../../README.md#develop)

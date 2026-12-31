# Lotus

Hosted Runwick worker and workflow recovery service.

Lotus resumes outstanding fiscal, archive and billing work on startup. It runs the handlers in [Jobs](../../lib/jobs/README.md) and publishes committed store changes through PostgreSQL. Use the same database, origin settings, signing keys and provider configuration required by the corresponding commands. Keep its health endpoint private.

On premises Rose performs this work itself. Do not start Lotus against a box database.

[Integration tests](../../../tests/apps/lotus) · [Run locally](../../../README.md#develop)

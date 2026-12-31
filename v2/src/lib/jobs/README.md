# Jobs

Runs background work and durable workflows inside Aster.

See `JobsSetup.cs` for registration and `RunwickOutbox.cs` for dispatch. Use a workflow keyed by the business operation when work waits for a person, a provider or a deadline.

Exercise retries and recovery against the stored business state. A payment with a lost response must be verified before another charge.

[Integration tests](../../../tests/lib/jobs) · [Setup and test commands](../../../README.md#develop)

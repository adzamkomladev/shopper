# Jobs

Registers Runwick jobs and durable workflows. The box runs the producer and worker in one process. Hosted
web apps and the hosted API only stage jobs. The hosted worker processes those jobs against the same
PostgreSQL database.

See [JobsSetup.cs](JobsSetup.cs) for registration and [RunwickOutbox.cs](RunwickOutbox.cs) for dispatch.
Jobs are staged in the command transaction. Use a workflow keyed by the business operation when work
waits for a person, a provider or a deadline.

[LiveNotifications.cs](LiveNotifications.cs) forwards store change hints from the hosted worker to the
SignalR service over PostgreSQL LISTEN and NOTIFY. The listener needs a direct connection or session pooling.
These hints carry IDs and a feed cursor. Clients recover missed updates from the durable feed.

[Integration tests](../../../tests/lib/jobs) · [Setup and test commands](../../../README.md#develop)

# Violet

Hosted SignalR service for Lily and Iris.

Violet authenticates till connections at `/hubs/store` and Inertia live subscriptions at `/inertia-live`. Store membership comes from device credentials or the signed session. Use the same persistent `SHOPPER_KEYS` as Iris.

The listener uses PostgreSQL LISTEN and needs a direct or session-pooled connection. Notifications tell clients to fetch committed updates. A reconnecting till resumes from its durable cursor. Route negotiation and WebSockets to the same instance.

[Integration tests](../../../tests/apps/violet) · [Run locally](../../../README.md#develop)

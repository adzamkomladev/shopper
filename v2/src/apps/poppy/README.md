# Poppy

Hosted JIT API for online shops and their tills.

Poppy serves the same register protocol as Rose. It commits commands and stages work in PostgreSQL. [Lotus](../lotus/README.md) processes that work, and [Violet](../violet/README.md) serves live connections. Poppy starts neither a worker nor a hub.

Expose the API and Violet’s `/hubs/store` on one HTTPS origin. Set `SHOPPER_API_ORIGIN` on Iris to that origin. Keep the shop code in the enrolment address shown to the seller.

[Integration tests](../../../tests/apps/poppy) · [Run locally](../../../README.md#develop)

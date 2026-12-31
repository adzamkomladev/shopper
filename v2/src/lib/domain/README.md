# Domain

Defines the rules shared by the till and server.

Keep calculations deterministic and free of I/O. Use Money for amounts, thousandths for quantities and basis points for rates. Callers supply dated tax rules.

When changing a sale calculation, check the golden day fixtures as well as the receipt and journal it produces.

[Integration tests](../../../tests/lib/domain) · [Setup and test commands](../../../README.md#develop)

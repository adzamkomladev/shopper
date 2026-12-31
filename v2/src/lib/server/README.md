# Server

Shared ASP.NET Core code for the APIs, web hosts, live service and worker. Each executable selects its responsibilities in its own Program.cs.

[ShopperHost](Setup/ShopperHost.cs) prepares the database and [Services](Setup/Services.cs) registers dependencies. [Registers](Registers/) owns device authentication and HTTP contracts. [Pages](Pages/) contains the staff routes shared by Iris and Rose, along with sign-in and permission checks used by Dahlia. [Live](Live/) handles authenticated subscriptions in Rose and Violet.

Keep business rules in Application and durable work in Jobs. [Host isolation tests](../../../tests/lib/server) exercise the real processes.

namespace Shopper.Persistence.Commands;

public sealed record ExportRequested(Guid OrgId, Guid JobId) : Job(OrgId);

public sealed record ImportCheckRequested(Guid OrgId, Guid ImportId, Guid RequestId) : Job(OrgId);

public sealed record FiscalHourDue(Guid OrgId, Guid StoreId, DateTimeOffset Hour) : Job(OrgId);

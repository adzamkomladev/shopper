/**
 * What a box sends Shopper's cloud while Online Orders is on (v1.5 Day 53), in the owner's words: every field of every
 * request it makes, keyed by its name on the wire. A test walks the relay's strict schemas against this list, so a
 * field cannot be added to the allowlist without being shown here. Ids that tie rows together are not listed.
 */
export const RESIDENCY = [
  {
    title: "Your shop's tax details",
    fields: [
      ["tin", "Tax ID (TIN)"],
      ["vatRegisteredFrom", "The date you registered for VAT"],
      ["priceMode", "Whether shelf prices include tax"],
      ["taxRules", "Tax rates and the dates they apply from"],
      ["purgeDays", "How long finished online orders stay in the cloud"],
    ],
  },
  {
    title: "Stores and branches",
    fields: [
      ["name", "Store, branch and category names"],
      ["storeId", "Which store each branch belongs to"],
    ],
  },
  {
    title: "Pickup and delivery",
    fields: [
      ["pickup", "Whether a branch offers pickup"],
      ["delivery", "Whether a branch delivers"],
      ["deliveryFee", "The delivery fee"],
      ["opens", "Opening time"],
      ["closes", "Closing time"],
      ["slotMinutes", "How long each order slot is"],
      ["slotCapacity", "How many orders a slot takes"],
      ["leadMinutes", "How soon an order can be collected"],
    ],
  },
  {
    title: "Products you show online",
    fields: [
      ["sku", "SKU"],
      ["categoryId", "Category"],
      ["parentId", "The department a category sits in"],
      ["onlineVisible", "Whether it is shown online"],
      ["taxClass", "Tax class"],
      ["baseUnit", "Unit it is sold in"],
      ["image", "Photo"],
      ["sha256", "A fingerprint of each photo, so it is sent once"],
      ["sizeBytes", "Each photo's file size"],
      ["contentType", "Each photo's file type"],
    ],
  },
  {
    title: "Prices and what is left",
    fields: [
      ["amount", "Selling price"],
      ["branchId", "The branch a price or stock level is for"],
      ["validFrom", "When a price starts"],
      ["validTo", "When a price ends"],
      ["available", "How many each branch can still sell online, after what you keep back"],
    ],
  },
  {
    title: "Customers who chose to see their receipts and points online",
    fields: [
      ["phone", "Phone number"],
      ["points", "Points balance, tier and recent points"],
      [
        "receipts",
        "Their receipts as printed, with the cashier's name and, on a VAT invoice, the buyer's TIN",
      ],
    ],
  },
  {
    title: "Online orders you took",
    fields: [
      ["status", "Where each order is: accepted, picking, ready, completed or refused"],
      ["open", "Which orders are still open on this box"],
    ],
  },
  {
    title: "Box health",
    fields: [["publishLagMs", "How long the box took to bring the online store up to date"]],
  },
] as const;

/** What never leaves the building, whatever is switched on. */
export const NEVER_PUBLISHED = [
  "Cost prices, margins and suppliers",
  "Stock movements, stock-take counts and wastage",
  "Sales history, shifts and Z-reports",
  "Every other customer, customers' credit and notes, and TINs not printed on a receipt they chose to share",
  "Staff and users (beyond the cashier's name on a shared receipt) and their permissions",
  "The audit log",
] as const;

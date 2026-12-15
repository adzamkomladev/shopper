ALTER TABLE "invoice" ADD COLUMN IF NOT EXISTS "vat" bigint DEFAULT 0 NOT NULL;--> statement-breakpoint
ALTER TABLE "licence_purchase" ADD COLUMN IF NOT EXISTS "vat" bigint DEFAULT 0 NOT NULL;

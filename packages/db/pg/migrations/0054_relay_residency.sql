ALTER TABLE "org" ADD COLUMN IF NOT EXISTS "relay_purge_days" integer DEFAULT 30 NOT NULL;--> statement-breakpoint
ALTER TABLE "relay_box" ADD COLUMN IF NOT EXISTS "maintenance_until" date;--> statement-breakpoint
ALTER TABLE "relay_box" ADD COLUMN IF NOT EXISTS "publish_lag_ms" integer;--> statement-breakpoint
ALTER TABLE "relay_box" ADD COLUMN IF NOT EXISTS "last_published_at" timestamp with time zone;--> statement-breakpoint
ALTER TABLE "org" DROP CONSTRAINT IF EXISTS "org_relay_purge_days";--> statement-breakpoint
ALTER TABLE "org" ADD CONSTRAINT "org_relay_purge_days" CHECK ("org"."relay_purge_days" BETWEEN 1 AND 365);

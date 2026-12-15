ALTER TABLE "licence_purchase" ADD COLUMN IF NOT EXISTS "kind" text DEFAULT 'licence' NOT NULL;--> statement-breakpoint
ALTER TABLE "licence_purchase" ADD COLUMN IF NOT EXISTS "renews_licence_id" uuid;--> statement-breakpoint
ALTER TABLE "licence_purchase" ADD COLUMN IF NOT EXISTS "renews_until" date;--> statement-breakpoint
ALTER TABLE "licence_purchase" DROP CONSTRAINT IF EXISTS "licence_purchase_renews_licence_id_renews_until_unique";--> statement-breakpoint
ALTER TABLE "licence_purchase" DROP CONSTRAINT IF EXISTS "purchase_kind";--> statement-breakpoint
ALTER TABLE "licence_purchase" ADD CONSTRAINT "licence_purchase_renews_licence_id_renews_until_unique" UNIQUE("renews_licence_id","renews_until");--> statement-breakpoint
ALTER TABLE "licence_purchase" ADD CONSTRAINT "purchase_kind" CHECK (("licence_purchase"."kind"='licence' AND "licence_purchase"."renews_licence_id" IS NULL AND "licence_purchase"."renews_until" IS NULL) OR ("licence_purchase"."kind"='renewal' AND "licence_purchase"."renews_licence_id" IS NOT NULL AND "licence_purchase"."renews_until" IS NOT NULL AND "licence_purchase"."licence_id" IS NULL));

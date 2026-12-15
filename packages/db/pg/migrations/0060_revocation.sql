CREATE TABLE IF NOT EXISTS "licence_revocation" (
	"licence_id" uuid PRIMARY KEY NOT NULL,
	"org_id" uuid NOT NULL CONSTRAINT "licence_revocation_org_id_org_id_fk" REFERENCES "public"."org"("id"),
	"revoked_at" timestamp with time zone NOT NULL,
	"replaced_by" uuid NOT NULL,
	"reason" text NOT NULL,
	CONSTRAINT "licence_revocation_replaced_by_unique" UNIQUE("replaced_by")
);

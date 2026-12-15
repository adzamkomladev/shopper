ALTER TABLE "registration_request" ADD COLUMN IF NOT EXISTS "offer" text DEFAULT 'cloud' NOT NULL;

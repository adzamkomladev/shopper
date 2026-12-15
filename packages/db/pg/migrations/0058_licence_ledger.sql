ALTER TABLE "journal_entry" DROP CONSTRAINT IF EXISTS "journal_entry_source_kind";--> statement-breakpoint
ALTER TABLE "journal_entry" ADD CONSTRAINT "journal_entry_source_kind" CHECK ("journal_entry"."source" IN ('sale', 'refund', 'order', 'credit', 'loyalty', 'shift', 'stock', 'settlement', 'licence', 'manual', 'reversal'));

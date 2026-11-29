-- ============================================================================
-- 04 - Georgian and English: each user's language, English category names
-- Applied after 03_platform_and_ordering.sql. Idempotent: safe to re-run.
-- ============================================================================

-- The language a user reads. Emails and notifications are written in it, because they are
-- produced when the user is not looking at the app (no browser language to go by).
-- Georgian is the default: the platform serves the Georgian market.
DO $$
BEGIN
    CREATE TYPE ui_language AS ENUM ('ka', 'en');
EXCEPTION
    WHEN duplicate_object THEN NULL;
END $$;

ALTER TABLE users ADD COLUMN IF NOT EXISTS preferred_language ui_language NOT NULL DEFAULT 'ka';

-- Category names in English. Required: the platform administrator curates a small category
-- tree, so both names can always be given. (Products keep name_en optional: ERP syncs import
-- them, and ERPs hold Georgian names only.) Existing categories start with their current name,
-- for an administrator to correct.
ALTER TABLE categories ADD COLUMN IF NOT EXISTS name_en varchar(150);
UPDATE categories SET name_en = name WHERE name_en IS NULL;
ALTER TABLE categories ALTER COLUMN name_en SET NOT NULL;

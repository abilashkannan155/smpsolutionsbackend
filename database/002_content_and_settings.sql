-- Additive schema migration for CMS pages and website settings.
CREATE TABLE IF NOT EXISTS content_pages (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 slug varchar(100) NOT NULL UNIQUE,
 title varchar(180) NOT NULL,
 content_json jsonb NOT NULL,
 is_published boolean NOT NULL DEFAULT false,
 created_at timestamptz NOT NULL DEFAULT now(),
 updated_at timestamptz NOT NULL DEFAULT now()
);
CREATE TABLE IF NOT EXISTS website_settings (
 key varchar(80) PRIMARY KEY,
 value_json jsonb NOT NULL,
 is_public boolean NOT NULL DEFAULT false,
 updated_at timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_content_pages_published_slug ON content_pages(is_published, slug);

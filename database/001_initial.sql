CREATE EXTENSION IF NOT EXISTS pgcrypto;
CREATE TABLE IF NOT EXISTS admin_users (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(), email varchar(254) NOT NULL UNIQUE, full_name varchar(120) NOT NULL,
 password_hash text NOT NULL, role varchar(40) NOT NULL CHECK(role IN ('super_admin','admin','content_editor')),
 is_active boolean NOT NULL DEFAULT true, created_at timestamptz NOT NULL DEFAULT now(),
 updated_at timestamptz NOT NULL DEFAULT now(), last_login_at timestamptz NULL
);
CREATE TABLE IF NOT EXISTS service_categories (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(), slug varchar(100) NOT NULL UNIQUE, name_en varchar(160) NOT NULL,
 name_ml varchar(160) NOT NULL, summary_en varchar(1000) NOT NULL, summary_ml varchar(1000) NOT NULL,
 is_published boolean NOT NULL DEFAULT true, sort_order integer NOT NULL DEFAULT 0
);
CREATE TABLE IF NOT EXISTS service_offerings (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(), category_id uuid NOT NULL REFERENCES service_categories(id) ON DELETE CASCADE,
 slug varchar(100) NOT NULL, name_en varchar(160) NOT NULL, name_ml varchar(160) NOT NULL,
 is_published boolean NOT NULL DEFAULT true, sort_order integer NOT NULL DEFAULT 0, UNIQUE(category_id,slug)
);
CREATE TABLE IF NOT EXISTS enquiries (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(), name varchar(100) NOT NULL, email varchar(254) NULL, phone varchar(32) NOT NULL,
 category_id uuid NOT NULL REFERENCES service_categories(id), service_id uuid NULL REFERENCES service_offerings(id) ON DELETE SET NULL,
 preferred_contact_method varchar(20) NOT NULL CHECK(preferred_contact_method IN ('phone','whatsapp','email')),
 message varchar(1000) NOT NULL, status varchar(40) NOT NULL DEFAULT 'new'
 CHECK(status IN ('new','in_progress','awaiting_customer','resolved','closed')), consent_at timestamptz NOT NULL,
 created_at timestamptz NOT NULL DEFAULT now(), updated_at timestamptz NOT NULL DEFAULT now(), internal_notes varchar(4000) NULL
);
CREATE INDEX IF NOT EXISTS ix_enquiries_created_at ON enquiries(created_at DESC);
CREATE INDEX IF NOT EXISTS ix_enquiries_status_created_at ON enquiries(status,created_at DESC);
CREATE TABLE IF NOT EXISTS audit_logs (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(), actor_user_id uuid NULL REFERENCES admin_users(id) ON DELETE SET NULL,
 action varchar(100) NOT NULL, entity_type varchar(100) NOT NULL, entity_id varchar(100) NOT NULL, details jsonb NULL,
 created_at timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_audit_logs_created_at ON audit_logs(created_at DESC);

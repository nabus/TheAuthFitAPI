-- Feature flags / A/B testing infra
CREATE TABLE IF NOT EXISTS feature_flags (
    id UUID PRIMARY KEY,
    key VARCHAR(100) NOT NULL,
    description TEXT NULL,
    enabled BOOLEAN NOT NULL DEFAULT TRUE,
    variants VARCHAR(500) NOT NULL DEFAULT 'control',
    weights VARCHAR(200) NOT NULL DEFAULT '100',
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX IF NOT EXISTS ix_feature_flags_key ON feature_flags (key);

CREATE TABLE IF NOT EXISTS feature_flag_assignments (
    id BIGSERIAL PRIMARY KEY,
    flag_id UUID NOT NULL REFERENCES feature_flags(id),
    subject_key VARCHAR(200) NOT NULL,
    variant VARCHAR(100) NOT NULL,
    assigned_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX IF NOT EXISTS ix_feature_flag_assignments_flag_subject
    ON feature_flag_assignments (flag_id, subject_key);

CREATE TABLE IF NOT EXISTS feature_flag_events (
    id BIGSERIAL PRIMARY KEY,
    flag_id UUID NOT NULL REFERENCES feature_flags(id),
    subject_key VARCHAR(200) NOT NULL,
    variant VARCHAR(100) NOT NULL,
    event_type VARCHAR(20) NOT NULL, -- EXPOSURE, CONVERSION
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_feature_flag_events_flag_variant_type
    ON feature_flag_events (flag_id, variant, event_type);

-- ============================================================================
-- 03 - platform company type, order numbers, missing permissions
-- Applied after 01_schema.sql and 02_seed.sql. Idempotent: safe to re-run.
-- ============================================================================

-- The platform administrator must belong to a company (users.company_id is NOT NULL),
-- and the operator of the marketplace is neither a distributor nor a retailer.
ALTER TYPE company_type ADD VALUE IF NOT EXISTS 'platform';

-- Order numbers (RS-2026-000123). A sequence, not "count + 1", so two simultaneous
-- checkouts can never receive the same number. Gaps after a rollback are expected.
CREATE SEQUENCE IF NOT EXISTS order_number_seq START 1;

INSERT INTO permissions (code, description) VALUES
    ('company.manage', 'Edit own company profile and delivery addresses'),
    ('catalog.manage', 'Manage the shared category tree')
ON CONFLICT (code) DO NOTHING;

INSERT INTO role_permissions (role_id, permission_id)
SELECT r.id, p.id
FROM (VALUES
    ('platform_admin',    ARRAY['company.manage', 'catalog.manage']),
    ('distributor_admin', ARRAY['company.manage']),
    ('retailer_admin',    ARRAY['company.manage'])
) AS m(role_code, perm_codes)
JOIN roles r       ON r.code = m.role_code
JOIN permissions p ON p.code = ANY (m.perm_codes)
ON CONFLICT DO NOTHING;

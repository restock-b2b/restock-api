-- ============================================================================
-- Restock - reference data (roles & permissions)
-- Idempotent: safe to re-run.
-- ============================================================================

INSERT INTO roles (code, name, description, is_system) VALUES
    ('platform_admin',     'Platform administrator', 'Full access to the whole platform',      true),
    ('distributor_admin',  'Distributor admin',      'Manages one distributor company',        true),
    ('distributor_manager','Sales manager',          'Confirms and fulfils incoming orders',   true),
    ('retailer_admin',     'Retailer admin',         'Manages one retail company and its staff', true),
    ('retailer_buyer',     'Buyer',                  'Places orders on behalf of a retailer',  true)
ON CONFLICT (code) DO NOTHING;

INSERT INTO permissions (code, description) VALUES
    ('companies.read',    'View company profiles'),
    ('companies.approve', 'Approve company registrations'),
    ('users.manage',      'Create and manage users inside own company'),
    ('partners.request',  'Request a partnership with a distributor'),
    ('partners.approve',  'Approve or reject retailer partnership requests'),
    ('products.read',     'Browse the catalog'),
    ('products.write',    'Create and edit products'),
    ('prices.read',       'See prices'),
    ('prices.write',      'Manage price lists'),
    ('inventory.read',    'See stock levels'),
    ('inventory.write',   'Adjust stock levels'),
    ('orders.create',     'Place orders'),
    ('orders.read.own',   'See own company orders'),
    ('orders.read.all',   'See all orders on the platform'),
    ('orders.approve',    'Confirm or reject incoming orders'),
    ('orders.fulfil',     'Move orders to shipped / delivered'),
    ('payments.record',   'Register payments against orders'),
    ('waybills.create',   'Generate RS.ge waybills'),
    ('integrations.manage','Configure ERP / RS.ge connections'),
    ('audit.read',        'Read the audit log')
ON CONFLICT (code) DO NOTHING;

-- platform_admin: everything
INSERT INTO role_permissions (role_id, permission_id)
SELECT r.id, p.id FROM roles r CROSS JOIN permissions p
WHERE r.code = 'platform_admin'
ON CONFLICT DO NOTHING;

-- role -> permission mapping for the non-admin roles
INSERT INTO role_permissions (role_id, permission_id)
SELECT r.id, p.id
FROM (VALUES
    ('distributor_admin',   ARRAY['companies.read','users.manage','partners.approve',
                                  'products.read','products.write','prices.read','prices.write',
                                  'inventory.read','inventory.write','orders.read.own',
                                  'orders.approve','orders.fulfil','payments.record',
                                  'waybills.create','integrations.manage','audit.read']),
    ('distributor_manager', ARRAY['companies.read','products.read','prices.read',
                                  'inventory.read','orders.read.own','orders.approve',
                                  'orders.fulfil','payments.record','waybills.create']),
    ('retailer_admin',      ARRAY['companies.read','users.manage','partners.request',
                                  'products.read','prices.read','inventory.read',
                                  'orders.create','orders.read.own','audit.read']),
    ('retailer_buyer',      ARRAY['products.read','prices.read','inventory.read',
                                  'orders.create','orders.read.own'])
) AS m(role_code, perm_codes)
JOIN roles r       ON r.code = m.role_code
JOIN permissions p ON p.code = ANY (m.perm_codes)
ON CONFLICT DO NOTHING;

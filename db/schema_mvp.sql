-- ============================================================================
-- Restock - B2B distribution platform
-- MVP schema: 16 tables (the full design in 01_schema.sql has 30)
--
-- What changed and why is documented inline. The cuts fall into three kinds:
--   (a) tables replaced by a column   - RBAC, brands, images, warehouses
--   (b) tables deferred to v2         - notifications, sync runs, waybill items
--   (c) headers removed, rows kept    - carts, price lists
--
-- Nothing here blocks the removed features later: each one is an additive
-- migration, not a reshape of what is below.
-- ============================================================================

CREATE EXTENSION IF NOT EXISTS citext;
CREATE EXTENSION IF NOT EXISTS pgcrypto;

-- ---------------------------------------------------------------------------
-- Enum types (13)
-- ---------------------------------------------------------------------------
CREATE TYPE company_type         AS ENUM ('distributor', 'retailer', 'both');
CREATE TYPE company_status       AS ENUM ('pending', 'active', 'suspended', 'rejected');
-- replaces the roles/permissions/role_permissions/user_roles tables
CREATE TYPE user_role            AS ENUM ('platform_admin', 'distributor_admin',
                                          'distributor_manager', 'retailer_admin',
                                          'retailer_buyer');
CREATE TYPE partnership_status   AS ENUM ('pending', 'approved', 'rejected', 'suspended');
CREATE TYPE revoke_reason        AS ENUM ('rotated', 'logout', 'logout_all', 'reuse_detected',
                                          'password_changed', 'admin_revoked');
CREATE TYPE account_token_purpose AS ENUM ('email_verification', 'password_reset', 'invitation');
CREATE TYPE unit_of_measure      AS ENUM ('pcs', 'kg', 'g', 'l', 'ml', 'm', 'pack', 'case');
CREATE TYPE order_status         AS ENUM ('draft', 'placed', 'confirmed', 'preparing',
                                          'shipped', 'delivered', 'cancelled', 'rejected');
CREATE TYPE payment_status       AS ENUM ('unpaid', 'partially_paid', 'paid', 'overdue', 'refunded');
CREATE TYPE payment_method       AS ENUM ('bank_transfer', 'cash', 'card', 'credit');
CREATE TYPE waybill_status       AS ENUM ('draft', 'created', 'activated', 'closed', 'cancelled', 'failed');
CREATE TYPE integration_provider AS ENUM ('rs_ge', 'fina', 'optimo', 'other');
CREATE TYPE sync_status          AS ENUM ('running', 'success', 'failed', 'partial');

CREATE FUNCTION set_updated_at() RETURNS trigger LANGUAGE plpgsql AS $fn$
BEGIN
    NEW.updated_at := now();
    RETURN NEW;
END $fn$;


-- ============================================================================
-- 1. IDENTITY  (6 tables, was 10)
-- ============================================================================

CREATE TABLE companies (
    id            uuid PRIMARY KEY DEFAULT uuidv7(),
    legal_name    varchar(255) NOT NULL,
    brand_name    varchar(255),
    tax_id        varchar(16)  NOT NULL,
    type          company_type   NOT NULL,
    status        company_status NOT NULL DEFAULT 'pending',
    email         citext,
    phone         varchar(32),
    legal_address text,
    bank_account  varchar(34),
    logo_url      text,
    vat_payer     boolean NOT NULL DEFAULT true,
    approved_at   timestamptz,
    created_at    timestamptz NOT NULL DEFAULT now(),
    updated_at    timestamptz NOT NULL DEFAULT now(),
    deleted_at    timestamptz,
    CONSTRAINT companies_tax_id_key    UNIQUE (tax_id),
    CONSTRAINT companies_tax_id_format CHECK (tax_id ~ '^[0-9]{9,11}$')
);
CREATE INDEX ix_companies_type_status ON companies (type, status) WHERE deleted_at IS NULL;

-- CHANGED: role is now a column, not four tables.
-- The permission matrix (role -> allowed actions) lives in C# as a static map
-- and is enforced with authorization policies. Cost: regranting needs a
-- redeploy. For five fixed roles that never changes, that is the right trade.
CREATE TABLE users (
    id                    uuid PRIMARY KEY DEFAULT uuidv7(),
    company_id            uuid NOT NULL REFERENCES companies (id) ON DELETE RESTRICT,
    email                 citext    NOT NULL,
    phone                 varchar(32),
    password_hash         text      NOT NULL,
    security_stamp        uuid      NOT NULL DEFAULT gen_random_uuid(),
    role                  user_role NOT NULL,
    first_name            varchar(100) NOT NULL,
    last_name             varchar(100) NOT NULL,
    is_active             boolean  NOT NULL DEFAULT true,
    email_confirmed_at    timestamptz,
    last_login_at         timestamptz,
    failed_login_attempts smallint NOT NULL DEFAULT 0,
    locked_until          timestamptz,
    created_at            timestamptz NOT NULL DEFAULT now(),
    updated_at            timestamptz NOT NULL DEFAULT now(),
    deleted_at            timestamptz
);
CREATE UNIQUE INDEX ux_users_email   ON users (email)      WHERE deleted_at IS NULL;
CREATE INDEX        ix_users_company ON users (company_id) WHERE deleted_at IS NULL;

-- UNCHANGED: this is the one place where cutting corners is not worth it.
-- Rotation + reuse detection, raw token never stored. See 01_schema.sql notes.
CREATE TABLE refresh_tokens (
    id             uuid PRIMARY KEY DEFAULT uuidv7(),
    user_id        uuid  NOT NULL REFERENCES users (id) ON DELETE CASCADE,
    token_hash     bytea NOT NULL,
    family_id      uuid  NOT NULL,
    issued_at      timestamptz NOT NULL DEFAULT now(),
    expires_at     timestamptz NOT NULL,
    revoked_at     timestamptz,
    revoked_reason revoke_reason,
    replaced_by_id uuid REFERENCES refresh_tokens (id) ON DELETE SET NULL,
    user_agent     text,
    ip_address     inet,
    device_label   varchar(120),
    CONSTRAINT refresh_tokens_token_hash_key UNIQUE (token_hash),
    CONSTRAINT refresh_tokens_hash_len   CHECK (octet_length(token_hash) = 32),
    CONSTRAINT refresh_tokens_expiry     CHECK (expires_at > issued_at),
    CONSTRAINT refresh_tokens_revocation CHECK (
        (revoked_at IS     NULL AND revoked_reason IS     NULL) OR
        (revoked_at IS NOT NULL AND revoked_reason IS NOT NULL))
);
CREATE INDEX ix_refresh_tokens_user_active ON refresh_tokens (user_id) WHERE revoked_at IS NULL;
CREATE INDEX ix_refresh_tokens_family      ON refresh_tokens (family_id);
CREATE INDEX ix_refresh_tokens_expires     ON refresh_tokens (expires_at);

CREATE TABLE account_tokens (
    id          uuid PRIMARY KEY DEFAULT uuidv7(),
    user_id     uuid  NOT NULL REFERENCES users (id) ON DELETE CASCADE,
    purpose     account_token_purpose NOT NULL,
    token_hash  bytea NOT NULL,
    expires_at  timestamptz NOT NULL,
    consumed_at timestamptz,
    created_at  timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT account_tokens_token_hash_key UNIQUE (token_hash),
    CONSTRAINT account_tokens_hash_len CHECK (octet_length(token_hash) = 32)
);
CREATE INDEX ix_account_tokens_user_purpose ON account_tokens (user_id, purpose)
    WHERE consumed_at IS NULL;

-- CHANGED: price_list_id is gone (no price_lists table). Customer-specific
-- pricing is now the discount_percent below, applied to the product base price.
CREATE TABLE partnerships (
    id                uuid PRIMARY KEY DEFAULT uuidv7(),
    distributor_id    uuid NOT NULL REFERENCES companies (id) ON DELETE CASCADE,
    retailer_id       uuid NOT NULL REFERENCES companies (id) ON DELETE CASCADE,
    status            partnership_status NOT NULL DEFAULT 'pending',
    credit_limit      numeric(14,2) NOT NULL DEFAULT 0,
    payment_term_days smallint      NOT NULL DEFAULT 0,
    discount_percent  numeric(5,2)  NOT NULL DEFAULT 0,
    requested_at      timestamptz NOT NULL DEFAULT now(),
    approved_at       timestamptz,
    approved_by       uuid REFERENCES users (id) ON DELETE SET NULL,
    note              text,
    created_at        timestamptz NOT NULL DEFAULT now(),
    updated_at        timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT partnerships_pair_key UNIQUE (distributor_id, retailer_id),
    CONSTRAINT partnerships_not_self CHECK (distributor_id <> retailer_id),
    CONSTRAINT partnerships_terms    CHECK (credit_limit >= 0 AND payment_term_days >= 0
                                            AND discount_percent BETWEEN 0 AND 100)
);
CREATE INDEX ix_partnerships_retailer ON partnerships (retailer_id, status);

CREATE TABLE addresses (
    id            uuid PRIMARY KEY DEFAULT uuidv7(),
    company_id    uuid NOT NULL REFERENCES companies (id) ON DELETE CASCADE,
    label         varchar(100) NOT NULL,
    line1         text NOT NULL,
    city          varchar(100) NOT NULL,
    region        varchar(100),
    latitude      numeric(9,6),
    longitude     numeric(9,6),
    contact_name  varchar(150),
    contact_phone varchar(32),
    is_default    boolean NOT NULL DEFAULT false,
    is_active     boolean NOT NULL DEFAULT true,
    created_at    timestamptz NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX ux_addresses_one_default ON addresses (company_id)
    WHERE is_default AND is_active;


-- ============================================================================
-- 2. CATALOG  (3 tables, was 8)
-- ============================================================================

CREATE TABLE categories (
    id         uuid PRIMARY KEY DEFAULT uuidv7(),
    parent_id  uuid REFERENCES categories (id) ON DELETE RESTRICT,
    name       varchar(150) NOT NULL,
    slug       varchar(150) NOT NULL UNIQUE,
    path       text NOT NULL,
    sort_order smallint NOT NULL DEFAULT 0,
    is_active  boolean NOT NULL DEFAULT true,
    CONSTRAINT categories_no_self_parent CHECK (parent_id IS NULL OR parent_id <> id)
);
CREATE INDEX ix_categories_parent ON categories (parent_id);
CREATE INDEX ix_categories_path   ON categories (path text_pattern_ops);

-- CHANGED, four merges into this one table:
--   brands         -> brand varchar. A text column with an index filters just
--                     as well; what is lost is the brand logo and a guarantee
--                     that "Coca-Cola" and "Coca Cola" are the same row.
--   product_images -> image_url + extra_images text[]. One primary image is
--                     what the catalog grid actually renders.
--   warehouses     -> dropped. Stock is per product, i.e. one warehouse per
--                     distributor. This is the biggest functional cut: a
--                     distributor with two depots cannot be modelled.
--   price_lists    -> base_price here, per-customer adjustment via
--                     partnerships.discount_percent.
CREATE TABLE products (
    id                 uuid PRIMARY KEY DEFAULT uuidv7(),
    distributor_id     uuid NOT NULL REFERENCES companies (id)  ON DELETE CASCADE,
    category_id        uuid NOT NULL REFERENCES categories (id) ON DELETE RESTRICT,
    sku                varchar(64)  NOT NULL,
    barcode            varchar(32),
    name               varchar(255) NOT NULL,
    name_en            varchar(255),
    brand              varchar(150),
    description        text,
    image_url          text,
    extra_images       text[],
    unit               unit_of_measure NOT NULL DEFAULT 'pcs',
    units_per_case     integer NOT NULL DEFAULT 1,
    min_order_qty      numeric(12,3) NOT NULL DEFAULT 1,
    base_price         numeric(14,4) NOT NULL DEFAULT 0,   -- net, VAT excluded
    vat_rate           numeric(5,2)  NOT NULL DEFAULT 18.00,
    stock_quantity     numeric(14,3) NOT NULL DEFAULT 0,
    reserved_quantity  numeric(14,3) NOT NULL DEFAULT 0,
    available_quantity numeric(14,3) GENERATED ALWAYS AS
                       (stock_quantity - reserved_quantity) STORED,
    reorder_level      numeric(14,3),
    is_active          boolean NOT NULL DEFAULT true,
    erp_external_id    varchar(64),
    stock_synced_at    timestamptz,
    created_at         timestamptz NOT NULL DEFAULT now(),
    updated_at         timestamptz NOT NULL DEFAULT now(),
    deleted_at         timestamptz,
    CONSTRAINT products_sku_key   UNIQUE (distributor_id, sku),
    CONSTRAINT products_positive  CHECK (units_per_case > 0 AND min_order_qty > 0
                                         AND base_price >= 0),
    CONSTRAINT products_stock     CHECK (stock_quantity >= 0 AND reserved_quantity >= 0),
    CONSTRAINT products_vat_range CHECK (vat_rate BETWEEN 0 AND 100)
);
CREATE INDEX ix_products_distributor ON products (distributor_id) WHERE deleted_at IS NULL;
CREATE INDEX ix_products_category    ON products (category_id)    WHERE is_active;
CREATE INDEX ix_products_brand       ON products (brand)          WHERE brand IS NOT NULL;
CREATE INDEX ix_products_barcode     ON products (barcode)        WHERE barcode IS NOT NULL;
CREATE UNIQUE INDEX ux_products_erp_id ON products (distributor_id, erp_external_id)
    WHERE erp_external_id IS NOT NULL;
CREATE INDEX ix_products_search ON products
    USING gin (to_tsvector('simple', name || ' ' || coalesce(name_en, '')));

-- KEPT: quantity-break pricing is what makes this a B2B catalog rather than a
-- webshop, so it survives the cut. What it lost is the price_lists header -
-- tiers now hang directly off the product.
-- Price resolution: highest min_quantity <= ordered qty, else base_price,
-- then minus partnerships.discount_percent.
CREATE TABLE price_tiers (
    id           uuid PRIMARY KEY DEFAULT uuidv7(),
    product_id   uuid NOT NULL REFERENCES products (id) ON DELETE CASCADE,
    min_quantity numeric(12,3) NOT NULL,
    unit_price   numeric(14,4) NOT NULL,
    updated_at   timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT price_tiers_key   UNIQUE (product_id, min_quantity),
    CONSTRAINT price_tiers_valid CHECK (unit_price >= 0 AND min_quantity > 1)
);


-- ============================================================================
-- 3. CART & ORDERS  (4 tables, was 6)
-- ============================================================================

-- CHANGED: the carts header table is gone. A cart is just the rows a user has
-- added; the distributor is read through products.distributor_id and the UI
-- groups by it. Checkout deletes the rows it converted.
CREATE TABLE cart_items (
    id         uuid PRIMARY KEY DEFAULT uuidv7(),
    user_id    uuid NOT NULL REFERENCES users (id)    ON DELETE CASCADE,
    product_id uuid NOT NULL REFERENCES products (id) ON DELETE CASCADE,
    quantity   numeric(12,3) NOT NULL,
    added_at   timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT cart_items_key      UNIQUE (user_id, product_id),
    CONSTRAINT cart_items_quantity CHECK (quantity > 0)
);
CREATE INDEX ix_cart_items_user ON cart_items (user_id);

-- CHANGED: warehouse_id dropped. Status timestamps kept, because they are what
-- order_status_history was mostly used to reconstruct.
CREATE TABLE orders (
    id                  uuid PRIMARY KEY DEFAULT uuidv7(),
    order_number        varchar(32) NOT NULL UNIQUE,
    retailer_id         uuid NOT NULL REFERENCES companies (id) ON DELETE RESTRICT,
    distributor_id      uuid NOT NULL REFERENCES companies (id) ON DELETE RESTRICT,
    placed_by           uuid REFERENCES users (id)     ON DELETE SET NULL,
    delivery_address_id uuid REFERENCES addresses (id) ON DELETE RESTRICT,
    status              order_status   NOT NULL DEFAULT 'draft',
    payment_status      payment_status NOT NULL DEFAULT 'unpaid',
    currency            char(3) NOT NULL DEFAULT 'GEL',
    subtotal            numeric(14,2) NOT NULL DEFAULT 0,
    discount_total      numeric(14,2) NOT NULL DEFAULT 0,
    vat_total           numeric(14,2) NOT NULL DEFAULT 0,
    total               numeric(14,2) NOT NULL DEFAULT 0,
    payment_term_days   smallint NOT NULL DEFAULT 0,
    due_date            date,
    requested_delivery_date date,
    customer_note       text,
    internal_note       text,
    placed_at           timestamptz,
    confirmed_at        timestamptz,
    shipped_at          timestamptz,
    delivered_at        timestamptz,
    cancelled_at        timestamptz,
    cancel_reason       text,
    created_at          timestamptz NOT NULL DEFAULT now(),
    updated_at          timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT orders_parties_differ CHECK (retailer_id <> distributor_id),
    CONSTRAINT orders_amounts        CHECK (subtotal >= 0 AND discount_total >= 0
                                            AND vat_total >= 0 AND total >= 0)
);
CREATE INDEX ix_orders_retailer    ON orders (retailer_id, status, placed_at DESC);
CREATE INDEX ix_orders_distributor ON orders (distributor_id, status, placed_at DESC);
CREATE INDEX ix_orders_due         ON orders (due_date) WHERE payment_status <> 'paid';

-- UNCHANGED: the snapshot columns are the whole point of this table.
CREATE TABLE order_items (
    id               uuid PRIMARY KEY DEFAULT uuidv7(),
    order_id         uuid NOT NULL REFERENCES orders (id) ON DELETE CASCADE,
    product_id       uuid REFERENCES products (id)        ON DELETE SET NULL,
    product_name     varchar(255) NOT NULL,
    sku              varchar(64)  NOT NULL,
    barcode          varchar(32),
    unit             unit_of_measure NOT NULL,
    quantity         numeric(12,3) NOT NULL,
    unit_price       numeric(14,4) NOT NULL,
    discount_percent numeric(5,2)  NOT NULL DEFAULT 0,
    vat_rate         numeric(5,2)  NOT NULL,
    line_net         numeric(14,2) NOT NULL,
    line_vat         numeric(14,2) NOT NULL,
    line_total       numeric(14,2) NOT NULL,
    CONSTRAINT order_items_quantity CHECK (quantity > 0),
    CONSTRAINT order_items_discount CHECK (discount_percent BETWEEN 0 AND 100)
);
CREATE INDEX ix_order_items_order   ON order_items (order_id);
CREATE INDEX ix_order_items_product ON order_items (product_id);

CREATE TABLE payments (
    id          uuid PRIMARY KEY DEFAULT uuidv7(),
    order_id    uuid NOT NULL REFERENCES orders (id) ON DELETE RESTRICT,
    amount      numeric(14,2) NOT NULL,
    method      payment_method NOT NULL,
    reference   varchar(100),
    paid_at     timestamptz NOT NULL DEFAULT now(),
    recorded_by uuid REFERENCES users (id) ON DELETE SET NULL,
    note        text,
    CONSTRAINT payments_amount CHECK (amount > 0)
);
CREATE INDEX ix_payments_order ON payments (order_id);


-- ============================================================================
-- 4. INTEGRATIONS  (2 tables, was 4)
-- ============================================================================

-- CHANGED: integration_sync_runs folded in as last_sync_* columns. You keep
-- "did the overnight import work?" and lose the run history; full history goes
-- to the application log, not the database.
CREATE TABLE integrations (
    id                    uuid PRIMARY KEY DEFAULT uuidv7(),
    company_id            uuid NOT NULL REFERENCES companies (id) ON DELETE CASCADE,
    provider              integration_provider NOT NULL,
    base_url              text,
    credentials_encrypted bytea NOT NULL,
    settings              jsonb NOT NULL DEFAULT '{}'::jsonb,
    is_active             boolean NOT NULL DEFAULT true,
    last_sync_at          timestamptz,
    last_sync_status      sync_status,
    last_sync_count       integer,
    last_sync_error       text,
    created_at            timestamptz NOT NULL DEFAULT now(),
    updated_at            timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT integrations_key UNIQUE (company_id, provider)
);

-- CHANGED: waybill_items dropped. The lines sent to RS.ge are generated from
-- order_items at send time, and the exact payload that went over the wire is
-- preserved in request_payload - which is the only copy that matters in a
-- dispute anyway.
CREATE TABLE waybills (
    id               uuid PRIMARY KEY DEFAULT uuidv7(),
    order_id         uuid NOT NULL REFERENCES orders (id) ON DELETE RESTRICT,
    status           waybill_status NOT NULL DEFAULT 'draft',
    rs_waybill_id    bigint,
    waybill_number   varchar(50),
    waybill_type     smallint,
    seller_tax_id    varchar(16) NOT NULL,
    buyer_tax_id     varchar(16) NOT NULL,
    start_address    text,
    end_address      text,
    driver_name      varchar(150),
    driver_tax_id    varchar(16),
    car_number       varchar(20),
    transport_cost   numeric(14,2) NOT NULL DEFAULT 0,
    activated_at     timestamptz,
    closed_at        timestamptz,
    request_payload  jsonb,
    response_payload jsonb,
    error_message    text,
    created_at       timestamptz NOT NULL DEFAULT now(),
    updated_at       timestamptz NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX ux_waybills_rs_id ON waybills (rs_waybill_id) WHERE rs_waybill_id IS NOT NULL;
CREATE INDEX ix_waybills_order ON waybills (order_id);


-- ============================================================================
-- 5. AUDIT  (1 table, was 2)
-- ============================================================================

-- CHANGED: absorbs order_status_history. An order's timeline is
--   SELECT * FROM audit_logs
--   WHERE entity_type = 'order' AND entity_id = $1 ORDER BY created_at;
-- which the index below already serves.
-- DROPPED: notifications. MVP notifies by email; in-app notifications need a
-- table, a bell icon and a read-state sync, and none of that is load-bearing.
CREATE TABLE audit_logs (
    id          uuid PRIMARY KEY DEFAULT uuidv7(),
    actor_id    uuid REFERENCES users (id)     ON DELETE SET NULL,
    company_id  uuid REFERENCES companies (id) ON DELETE SET NULL,
    action      varchar(60) NOT NULL,
    entity_type varchar(60) NOT NULL,
    entity_id   uuid,
    changes     jsonb,
    ip_address  inet,
    user_agent  text,
    created_at  timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_audit_logs_entity ON audit_logs (entity_type, entity_id, created_at DESC);
CREATE INDEX ix_audit_logs_actor  ON audit_logs (actor_id, created_at DESC);


-- ============================================================================
-- 6. updated_at triggers
-- ============================================================================
CREATE TRIGGER trg_companies_updated    BEFORE UPDATE ON companies    FOR EACH ROW EXECUTE FUNCTION set_updated_at();
CREATE TRIGGER trg_users_updated        BEFORE UPDATE ON users        FOR EACH ROW EXECUTE FUNCTION set_updated_at();
CREATE TRIGGER trg_partnerships_updated BEFORE UPDATE ON partnerships FOR EACH ROW EXECUTE FUNCTION set_updated_at();
CREATE TRIGGER trg_products_updated     BEFORE UPDATE ON products     FOR EACH ROW EXECUTE FUNCTION set_updated_at();
CREATE TRIGGER trg_price_tiers_updated  BEFORE UPDATE ON price_tiers  FOR EACH ROW EXECUTE FUNCTION set_updated_at();
CREATE TRIGGER trg_orders_updated       BEFORE UPDATE ON orders       FOR EACH ROW EXECUTE FUNCTION set_updated_at();
CREATE TRIGGER trg_waybills_updated     BEFORE UPDATE ON waybills     FOR EACH ROW EXECUTE FUNCTION set_updated_at();
CREATE TRIGGER trg_integrations_updated BEFORE UPDATE ON integrations FOR EACH ROW EXECUTE FUNCTION set_updated_at();

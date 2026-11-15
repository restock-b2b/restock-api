-- ============================================================================
-- Restock - B2B distribution platform
-- PostgreSQL 18 schema
--
-- Model: multi-tenant marketplace. Many DISTRIBUTOR companies each publish
-- their own catalog, stock and price lists; many RETAILER companies order
-- from them. A retailer only sees a distributor's prices after that
-- distributor approves the partnership. One order always belongs to exactly
-- one (retailer, distributor) pair.
-- ============================================================================

CREATE EXTENSION IF NOT EXISTS citext;     -- case-insensitive email
CREATE EXTENSION IF NOT EXISTS pgcrypto;   -- gen_random_uuid / gen_random_bytes

-- ---------------------------------------------------------------------------
-- Enum types
-- ---------------------------------------------------------------------------
CREATE TYPE company_type         AS ENUM ('distributor', 'retailer', 'both');
CREATE TYPE company_status       AS ENUM ('pending', 'active', 'suspended', 'rejected');
CREATE TYPE partnership_status   AS ENUM ('pending', 'approved', 'rejected', 'suspended');
CREATE TYPE revoke_reason        AS ENUM ('rotated', 'logout', 'logout_all', 'reuse_detected',
                                          'password_changed', 'admin_revoked');
CREATE TYPE account_token_purpose AS ENUM ('email_verification', 'password_reset', 'invitation');
CREATE TYPE unit_of_measure      AS ENUM ('pcs', 'kg', 'g', 'l', 'ml', 'm', 'pack', 'case');
CREATE TYPE cart_status          AS ENUM ('active', 'converted', 'abandoned');
CREATE TYPE order_status         AS ENUM ('draft', 'placed', 'confirmed', 'preparing',
                                          'shipped', 'delivered', 'cancelled', 'rejected');
CREATE TYPE payment_status       AS ENUM ('unpaid', 'partially_paid', 'paid', 'overdue', 'refunded');
CREATE TYPE payment_method       AS ENUM ('bank_transfer', 'cash', 'card', 'credit');
CREATE TYPE waybill_status       AS ENUM ('draft', 'created', 'activated', 'closed', 'cancelled', 'failed');
CREATE TYPE integration_provider AS ENUM ('rs_ge', 'fina', 'optimo', 'other');
CREATE TYPE sync_entity          AS ENUM ('products', 'stock', 'prices', 'partners', 'invoices');
CREATE TYPE sync_status          AS ENUM ('running', 'success', 'failed', 'partial');

-- Shared updated_at trigger function
CREATE FUNCTION set_updated_at() RETURNS trigger LANGUAGE plpgsql AS $fn$
BEGIN
    NEW.updated_at := now();
    RETURN NEW;
END $fn$;


-- ============================================================================
-- 1. IDENTITY & AUTH
-- ============================================================================

CREATE TABLE companies (
    id             uuid PRIMARY KEY DEFAULT uuidv7(),
    legal_name     varchar(255) NOT NULL,
    brand_name     varchar(255),
    tax_id         varchar(16)  NOT NULL,            -- sakidentifikacio kodi
    type           company_type   NOT NULL,
    status         company_status NOT NULL DEFAULT 'pending',
    email          citext,
    phone          varchar(32),
    legal_address  text,
    bank_account   varchar(34),                      -- IBAN
    logo_url       text,
    vat_payer      boolean NOT NULL DEFAULT true,
    approved_at    timestamptz,
    created_at     timestamptz NOT NULL DEFAULT now(),
    updated_at     timestamptz NOT NULL DEFAULT now(),
    deleted_at     timestamptz,
    CONSTRAINT companies_tax_id_key    UNIQUE (tax_id),
    CONSTRAINT companies_tax_id_format CHECK (tax_id ~ '^[0-9]{9,11}$')
);
CREATE INDEX ix_companies_type_status ON companies (type, status) WHERE deleted_at IS NULL;

CREATE TABLE users (
    id                    uuid PRIMARY KEY DEFAULT uuidv7(),
    company_id            uuid NOT NULL REFERENCES companies (id) ON DELETE RESTRICT,
    email                 citext NOT NULL,
    phone                 varchar(32),
    password_hash         text   NOT NULL,           -- BCrypt / ASP.NET Identity hash
    security_stamp        uuid   NOT NULL DEFAULT gen_random_uuid(),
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

CREATE TABLE roles (
    id          smallint PRIMARY KEY GENERATED ALWAYS AS IDENTITY,
    code        varchar(50)  NOT NULL UNIQUE,        -- platform_admin, distributor_admin, ...
    name        varchar(100) NOT NULL,
    description text,
    is_system   boolean NOT NULL DEFAULT false
);

CREATE TABLE permissions (
    id          smallint PRIMARY KEY GENERATED ALWAYS AS IDENTITY,
    code        varchar(100) NOT NULL UNIQUE,        -- orders.approve, products.write, ...
    description text
);

CREATE TABLE role_permissions (
    role_id       smallint NOT NULL REFERENCES roles (id)       ON DELETE CASCADE,
    permission_id smallint NOT NULL REFERENCES permissions (id) ON DELETE CASCADE,
    PRIMARY KEY (role_id, permission_id)
);

CREATE TABLE user_roles (
    user_id    uuid     NOT NULL REFERENCES users (id) ON DELETE CASCADE,
    role_id    smallint NOT NULL REFERENCES roles (id) ON DELETE RESTRICT,
    granted_at timestamptz NOT NULL DEFAULT now(),
    granted_by uuid REFERENCES users (id) ON DELETE SET NULL,
    PRIMARY KEY (user_id, role_id)
);

-- ---------------------------------------------------------------------------
-- JWT refresh tokens: rotation + reuse detection
--
-- The access token is a short-lived JWT (10-15 min) and is NEVER stored here.
-- Only the refresh token is persisted, and only as a SHA-256 hash, so a
-- database leak does not hand an attacker live sessions.
--
-- Rotation:  every /auth/refresh call revokes the presented row
--            (revoked_reason = 'rotated', replaced_by_id -> the new row) and
--            issues a new row inside the SAME family_id.
-- Reuse:     if a row that is ALREADY revoked is presented, the token was
--            stolen and replayed -> revoke the whole family_id with
--            'reuse_detected' and force a re-login.
-- Logout all / password change: bump users.security_stamp and revoke every
--            non-revoked row for that user.
-- ---------------------------------------------------------------------------
CREATE TABLE refresh_tokens (
    id             uuid PRIMARY KEY DEFAULT uuidv7(),
    user_id        uuid  NOT NULL REFERENCES users (id) ON DELETE CASCADE,
    token_hash     bytea NOT NULL,                   -- SHA-256(raw token), 32 bytes
    family_id      uuid  NOT NULL,                   -- one login session = one family
    issued_at      timestamptz NOT NULL DEFAULT now(),
    expires_at     timestamptz NOT NULL,
    revoked_at     timestamptz,
    revoked_reason revoke_reason,
    replaced_by_id uuid REFERENCES refresh_tokens (id) ON DELETE SET NULL,
    user_agent     text,
    ip_address     inet,
    device_label   varchar(120),                     -- shown on the "active sessions" screen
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

-- Single-use tokens: email verification, password reset, staff invitations.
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

-- ---------------------------------------------------------------------------
-- Distributor <-> retailer trading relationship
-- ---------------------------------------------------------------------------
CREATE TABLE partnerships (
    id                uuid PRIMARY KEY DEFAULT uuidv7(),
    distributor_id    uuid NOT NULL REFERENCES companies (id) ON DELETE CASCADE,
    retailer_id       uuid NOT NULL REFERENCES companies (id) ON DELETE CASCADE,
    status            partnership_status NOT NULL DEFAULT 'pending',
    price_list_id     uuid,                          -- FK added after price_lists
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
    line2         text,
    city          varchar(100) NOT NULL,
    region        varchar(100),
    postal_code   varchar(20),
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
-- 2. CATALOG, PRICING & STOCK
-- ============================================================================

-- Global category tree, curated by the platform admin so retailers can browse
-- across distributors with one taxonomy.
CREATE TABLE categories (
    id         uuid PRIMARY KEY DEFAULT uuidv7(),
    parent_id  uuid REFERENCES categories (id) ON DELETE RESTRICT,
    name       varchar(150) NOT NULL,
    slug       varchar(150) NOT NULL UNIQUE,
    path       text NOT NULL,                        -- '/beverages/water' materialized path
    sort_order smallint NOT NULL DEFAULT 0,
    icon_url   text,
    is_active  boolean NOT NULL DEFAULT true,
    CONSTRAINT categories_no_self_parent CHECK (parent_id IS NULL OR parent_id <> id)
);
CREATE INDEX ix_categories_parent ON categories (parent_id);
CREATE INDEX ix_categories_path   ON categories (path text_pattern_ops);

CREATE TABLE brands (
    id       uuid PRIMARY KEY DEFAULT uuidv7(),
    name     varchar(150) NOT NULL UNIQUE,
    slug     varchar(150) NOT NULL UNIQUE,
    logo_url text
);

CREATE TABLE products (
    id              uuid PRIMARY KEY DEFAULT uuidv7(),
    distributor_id  uuid NOT NULL REFERENCES companies (id)  ON DELETE CASCADE,
    category_id     uuid NOT NULL REFERENCES categories (id) ON DELETE RESTRICT,
    brand_id        uuid REFERENCES brands (id) ON DELETE SET NULL,
    sku             varchar(64)  NOT NULL,           -- distributor's own article no.
    barcode         varchar(32),                     -- EAN-13
    name            varchar(255) NOT NULL,
    name_en         varchar(255),
    description     text,
    unit            unit_of_measure NOT NULL DEFAULT 'pcs',
    units_per_case  integer NOT NULL DEFAULT 1,      -- box quantity for B2B ordering
    min_order_qty   numeric(12,3) NOT NULL DEFAULT 1,
    weight_grams    integer,
    vat_rate        numeric(5,2) NOT NULL DEFAULT 18.00,
    is_active       boolean NOT NULL DEFAULT true,
    erp_external_id varchar(64),                     -- id in FINA / Optimo
    created_at      timestamptz NOT NULL DEFAULT now(),
    updated_at      timestamptz NOT NULL DEFAULT now(),
    deleted_at      timestamptz,
    CONSTRAINT products_sku_key   UNIQUE (distributor_id, sku),
    CONSTRAINT products_positive  CHECK (units_per_case > 0 AND min_order_qty > 0),
    CONSTRAINT products_vat_range CHECK (vat_rate BETWEEN 0 AND 100)
);
CREATE INDEX ix_products_distributor ON products (distributor_id) WHERE deleted_at IS NULL;
CREATE INDEX ix_products_category    ON products (category_id)    WHERE is_active;
CREATE INDEX ix_products_barcode     ON products (barcode)        WHERE barcode IS NOT NULL;
CREATE UNIQUE INDEX ux_products_erp_id ON products (distributor_id, erp_external_id)
    WHERE erp_external_id IS NOT NULL;
-- full-text search over the catalog
CREATE INDEX ix_products_search ON products
    USING gin (to_tsvector('simple', name || ' ' || coalesce(name_en, '')));

CREATE TABLE product_images (
    id         uuid PRIMARY KEY DEFAULT uuidv7(),
    product_id uuid NOT NULL REFERENCES products (id) ON DELETE CASCADE,
    url        text NOT NULL,
    alt_text   varchar(255),
    sort_order smallint NOT NULL DEFAULT 0,
    is_primary boolean  NOT NULL DEFAULT false
);
CREATE UNIQUE INDEX ux_product_images_primary ON product_images (product_id) WHERE is_primary;

-- A distributor can run several price lists (default / VIP / regional) and
-- attach one to each partnership.
CREATE TABLE price_lists (
    id             uuid PRIMARY KEY DEFAULT uuidv7(),
    distributor_id uuid NOT NULL REFERENCES companies (id) ON DELETE CASCADE,
    name           varchar(150) NOT NULL,
    currency       char(3) NOT NULL DEFAULT 'GEL',
    is_default     boolean NOT NULL DEFAULT false,
    valid_from     date,
    valid_to       date,
    is_active      boolean NOT NULL DEFAULT true,
    created_at     timestamptz NOT NULL DEFAULT now(),
    updated_at     timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT price_lists_name_key UNIQUE (distributor_id, name),
    CONSTRAINT price_lists_validity CHECK (valid_to IS NULL OR valid_from IS NULL
                                           OR valid_to >= valid_from)
);
CREATE UNIQUE INDEX ux_price_lists_one_default ON price_lists (distributor_id)
    WHERE is_default AND is_active;

ALTER TABLE partnerships
    ADD CONSTRAINT partnerships_price_list_fk
    FOREIGN KEY (price_list_id) REFERENCES price_lists (id) ON DELETE SET NULL;

-- Tiered pricing: one row per (list, product, min_quantity) break.
CREATE TABLE price_list_items (
    id            uuid PRIMARY KEY DEFAULT uuidv7(),
    price_list_id uuid NOT NULL REFERENCES price_lists (id) ON DELETE CASCADE,
    product_id    uuid NOT NULL REFERENCES products (id)    ON DELETE CASCADE,
    min_quantity  numeric(12,3) NOT NULL DEFAULT 1,
    unit_price    numeric(14,4) NOT NULL,             -- net, VAT excluded
    updated_at    timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT price_list_items_key   UNIQUE (price_list_id, product_id, min_quantity),
    CONSTRAINT price_list_items_valid CHECK (unit_price >= 0 AND min_quantity > 0)
);
CREATE INDEX ix_price_list_items_product ON price_list_items (product_id);

CREATE TABLE warehouses (
    id              uuid PRIMARY KEY DEFAULT uuidv7(),
    distributor_id  uuid NOT NULL REFERENCES companies (id) ON DELETE CASCADE,
    name            varchar(150) NOT NULL,
    address         text,
    city            varchar(100),
    erp_external_id varchar(64),
    is_active       boolean NOT NULL DEFAULT true,
    CONSTRAINT warehouses_name_key UNIQUE (distributor_id, name)
);

-- Stock levels, kept in sync from the ERP and cached in Redis (cache-aside,
-- short TTL + invalidation on every sync and every reservation).
CREATE TABLE inventory (
    id                 uuid PRIMARY KEY DEFAULT uuidv7(),
    warehouse_id       uuid NOT NULL REFERENCES warehouses (id) ON DELETE CASCADE,
    product_id         uuid NOT NULL REFERENCES products (id)   ON DELETE CASCADE,
    quantity_on_hand   numeric(14,3) NOT NULL DEFAULT 0,
    quantity_reserved  numeric(14,3) NOT NULL DEFAULT 0,
    quantity_available numeric(14,3) GENERATED ALWAYS AS
                       (quantity_on_hand - quantity_reserved) STORED,
    reorder_level      numeric(14,3),
    last_synced_at     timestamptz,
    updated_at         timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT inventory_key      UNIQUE (warehouse_id, product_id),
    CONSTRAINT inventory_positive CHECK (quantity_on_hand >= 0 AND quantity_reserved >= 0)
);
CREATE INDEX ix_inventory_product ON inventory (product_id);


-- ============================================================================
-- 3. CART & ORDERS
-- ============================================================================

-- One active cart per (retailer, distributor): an order cannot mix suppliers.
CREATE TABLE carts (
    id             uuid PRIMARY KEY DEFAULT uuidv7(),
    retailer_id    uuid NOT NULL REFERENCES companies (id) ON DELETE CASCADE,
    distributor_id uuid NOT NULL REFERENCES companies (id) ON DELETE CASCADE,
    created_by     uuid NOT NULL REFERENCES users (id)     ON DELETE CASCADE,
    status         cart_status NOT NULL DEFAULT 'active',
    created_at     timestamptz NOT NULL DEFAULT now(),
    updated_at     timestamptz NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX ux_carts_active ON carts (retailer_id, distributor_id, created_by)
    WHERE status = 'active';

CREATE TABLE cart_items (
    id         uuid PRIMARY KEY DEFAULT uuidv7(),
    cart_id    uuid NOT NULL REFERENCES carts (id)    ON DELETE CASCADE,
    product_id uuid NOT NULL REFERENCES products (id) ON DELETE CASCADE,
    quantity   numeric(12,3) NOT NULL,
    unit_price numeric(14,4) NOT NULL,                -- snapshot, re-checked at checkout
    added_at   timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT cart_items_key      UNIQUE (cart_id, product_id),
    CONSTRAINT cart_items_quantity CHECK (quantity > 0)
);

CREATE TABLE orders (
    id                   uuid PRIMARY KEY DEFAULT uuidv7(),
    order_number         varchar(32) NOT NULL UNIQUE,  -- RS-2026-000123
    retailer_id          uuid NOT NULL REFERENCES companies (id) ON DELETE RESTRICT,
    distributor_id       uuid NOT NULL REFERENCES companies (id) ON DELETE RESTRICT,
    placed_by            uuid REFERENCES users (id)     ON DELETE SET NULL,
    delivery_address_id  uuid REFERENCES addresses (id) ON DELETE RESTRICT,
    warehouse_id         uuid REFERENCES warehouses (id) ON DELETE SET NULL,
    status               order_status   NOT NULL DEFAULT 'draft',
    payment_status       payment_status NOT NULL DEFAULT 'unpaid',
    currency             char(3) NOT NULL DEFAULT 'GEL',
    subtotal             numeric(14,2) NOT NULL DEFAULT 0,   -- net of VAT and discount
    discount_total       numeric(14,2) NOT NULL DEFAULT 0,
    vat_total            numeric(14,2) NOT NULL DEFAULT 0,
    total                numeric(14,2) NOT NULL DEFAULT 0,   -- gross payable
    payment_term_days    smallint NOT NULL DEFAULT 0,
    due_date             date,
    requested_delivery_date date,
    customer_note        text,
    internal_note        text,
    placed_at            timestamptz,
    confirmed_at         timestamptz,
    shipped_at           timestamptz,
    delivered_at         timestamptz,
    cancelled_at         timestamptz,
    cancel_reason        text,
    created_at           timestamptz NOT NULL DEFAULT now(),
    updated_at           timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT orders_parties_differ CHECK (retailer_id <> distributor_id),
    CONSTRAINT orders_amounts        CHECK (subtotal >= 0 AND discount_total >= 0
                                            AND vat_total >= 0 AND total >= 0)
);
CREATE INDEX ix_orders_retailer    ON orders (retailer_id, status, placed_at DESC);
CREATE INDEX ix_orders_distributor ON orders (distributor_id, status, placed_at DESC);
CREATE INDEX ix_orders_due         ON orders (due_date) WHERE payment_status <> 'paid';

CREATE TABLE order_items (
    id               uuid PRIMARY KEY DEFAULT uuidv7(),
    order_id         uuid NOT NULL REFERENCES orders (id)   ON DELETE CASCADE,
    product_id       uuid REFERENCES products (id)          ON DELETE SET NULL,
    -- snapshots: the order must stay readable even if the product is edited
    product_name     varchar(255) NOT NULL,
    sku              varchar(64)  NOT NULL,
    barcode          varchar(32),
    unit             unit_of_measure NOT NULL,
    quantity         numeric(12,3) NOT NULL,
    unit_price       numeric(14,4) NOT NULL,
    discount_percent numeric(5,2)  NOT NULL DEFAULT 0,
    vat_rate         numeric(5,2)  NOT NULL,
    line_net         numeric(14,2) NOT NULL,          -- qty * price - discount
    line_vat         numeric(14,2) NOT NULL,
    line_total       numeric(14,2) NOT NULL,
    CONSTRAINT order_items_quantity CHECK (quantity > 0),
    CONSTRAINT order_items_discount CHECK (discount_percent BETWEEN 0 AND 100)
);
CREATE INDEX ix_order_items_order   ON order_items (order_id);
CREATE INDEX ix_order_items_product ON order_items (product_id);

CREATE TABLE order_status_history (
    id          uuid PRIMARY KEY DEFAULT uuidv7(),
    order_id    uuid NOT NULL REFERENCES orders (id) ON DELETE CASCADE,
    from_status order_status,
    to_status   order_status NOT NULL,
    changed_by  uuid REFERENCES users (id) ON DELETE SET NULL,
    note        text,
    created_at  timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_order_status_history_order ON order_status_history (order_id, created_at);

CREATE TABLE payments (
    id          uuid PRIMARY KEY DEFAULT uuidv7(),
    order_id    uuid NOT NULL REFERENCES orders (id) ON DELETE RESTRICT,
    amount      numeric(14,2) NOT NULL,
    method      payment_method NOT NULL,
    reference   varchar(100),                        -- bank transaction id
    paid_at     timestamptz NOT NULL DEFAULT now(),
    recorded_by uuid REFERENCES users (id) ON DELETE SET NULL,
    note        text,
    CONSTRAINT payments_amount CHECK (amount > 0)
);
CREATE INDEX ix_payments_order ON payments (order_id);


-- ============================================================================
-- 4. INTEGRATIONS (RS.ge waybills, FINA / Optimo ERP)
-- ============================================================================

CREATE TABLE integration_connections (
    id                   uuid PRIMARY KEY DEFAULT uuidv7(),
    company_id           uuid NOT NULL REFERENCES companies (id) ON DELETE CASCADE,
    provider             integration_provider NOT NULL,
    base_url             text,
    credentials_encrypted bytea NOT NULL,            -- AES-encrypted blob, key outside the DB
    settings             jsonb NOT NULL DEFAULT '{}'::jsonb,
    is_active            boolean NOT NULL DEFAULT true,
    last_sync_at         timestamptz,
    created_at           timestamptz NOT NULL DEFAULT now(),
    updated_at           timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT integration_connections_key UNIQUE (company_id, provider)
);

CREATE TABLE integration_sync_runs (
    id                uuid PRIMARY KEY DEFAULT uuidv7(),
    connection_id     uuid NOT NULL REFERENCES integration_connections (id) ON DELETE CASCADE,
    entity            sync_entity NOT NULL,
    status            sync_status NOT NULL DEFAULT 'running',
    started_at        timestamptz NOT NULL DEFAULT now(),
    finished_at       timestamptz,
    records_processed integer NOT NULL DEFAULT 0,
    records_failed    integer NOT NULL DEFAULT 0,
    error_message     text
);
CREATE INDEX ix_sync_runs_connection ON integration_sync_runs (connection_id, started_at DESC);

-- RS.ge waybill (zednadebi) generated for a delivered order.
CREATE TABLE waybills (
    id             uuid PRIMARY KEY DEFAULT uuidv7(),
    order_id       uuid NOT NULL REFERENCES orders (id) ON DELETE RESTRICT,
    status         waybill_status NOT NULL DEFAULT 'draft',
    rs_waybill_id  bigint,                           -- id returned by RS.ge
    waybill_number varchar(50),
    waybill_type   smallint,                         -- RS.ge type code
    seller_tax_id  varchar(16) NOT NULL,
    buyer_tax_id   varchar(16) NOT NULL,
    start_address  text,
    end_address    text,
    driver_name    varchar(150),
    driver_tax_id  varchar(16),
    car_number     varchar(20),
    transport_cost numeric(14,2) NOT NULL DEFAULT 0,
    activated_at   timestamptz,
    closed_at      timestamptz,
    request_payload  jsonb,                          -- kept for audit / debugging
    response_payload jsonb,
    error_message  text,
    created_at     timestamptz NOT NULL DEFAULT now(),
    updated_at     timestamptz NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX ux_waybills_rs_id ON waybills (rs_waybill_id) WHERE rs_waybill_id IS NOT NULL;
CREATE INDEX ix_waybills_order ON waybills (order_id);

CREATE TABLE waybill_items (
    id            uuid PRIMARY KEY DEFAULT uuidv7(),
    waybill_id    uuid NOT NULL REFERENCES waybills (id)    ON DELETE CASCADE,
    order_item_id uuid REFERENCES order_items (id)          ON DELETE SET NULL,
    rs_goods_id   bigint,
    name          varchar(255) NOT NULL,
    unit          varchar(20)  NOT NULL,
    barcode       varchar(32),
    quantity      numeric(12,3) NOT NULL,
    unit_price    numeric(14,4) NOT NULL,
    amount        numeric(14,2) NOT NULL,
    CONSTRAINT waybill_items_quantity CHECK (quantity > 0)
);
CREATE INDEX ix_waybill_items_waybill ON waybill_items (waybill_id);


-- ============================================================================
-- 5. PLATFORM SERVICES
-- ============================================================================

CREATE TABLE notifications (
    id         uuid PRIMARY KEY DEFAULT uuidv7(),
    user_id    uuid NOT NULL REFERENCES users (id) ON DELETE CASCADE,
    type       varchar(60) NOT NULL,                 -- order.confirmed, stock.low, ...
    title      varchar(200) NOT NULL,
    body       text,
    payload    jsonb NOT NULL DEFAULT '{}'::jsonb,
    read_at    timestamptz,
    created_at timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_notifications_unread ON notifications (user_id, created_at DESC)
    WHERE read_at IS NULL;

CREATE TABLE audit_logs (
    id          uuid PRIMARY KEY DEFAULT uuidv7(),
    actor_id    uuid REFERENCES users (id)     ON DELETE SET NULL,
    company_id  uuid REFERENCES companies (id) ON DELETE SET NULL,
    action      varchar(60) NOT NULL,                -- create, update, delete, login, ...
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
CREATE TRIGGER trg_companies_updated   BEFORE UPDATE ON companies   FOR EACH ROW EXECUTE FUNCTION set_updated_at();
CREATE TRIGGER trg_users_updated       BEFORE UPDATE ON users       FOR EACH ROW EXECUTE FUNCTION set_updated_at();
CREATE TRIGGER trg_partnerships_updated BEFORE UPDATE ON partnerships FOR EACH ROW EXECUTE FUNCTION set_updated_at();
CREATE TRIGGER trg_products_updated    BEFORE UPDATE ON products    FOR EACH ROW EXECUTE FUNCTION set_updated_at();
CREATE TRIGGER trg_price_lists_updated BEFORE UPDATE ON price_lists FOR EACH ROW EXECUTE FUNCTION set_updated_at();
CREATE TRIGGER trg_price_items_updated BEFORE UPDATE ON price_list_items FOR EACH ROW EXECUTE FUNCTION set_updated_at();
CREATE TRIGGER trg_inventory_updated   BEFORE UPDATE ON inventory   FOR EACH ROW EXECUTE FUNCTION set_updated_at();
CREATE TRIGGER trg_carts_updated       BEFORE UPDATE ON carts       FOR EACH ROW EXECUTE FUNCTION set_updated_at();
CREATE TRIGGER trg_orders_updated      BEFORE UPDATE ON orders      FOR EACH ROW EXECUTE FUNCTION set_updated_at();
CREATE TRIGGER trg_waybills_updated    BEFORE UPDATE ON waybills    FOR EACH ROW EXECUTE FUNCTION set_updated_at();
CREATE TRIGGER trg_connections_updated BEFORE UPDATE ON integration_connections FOR EACH ROW EXECUTE FUNCTION set_updated_at();

-- ============================================================
-- The Auth Fit (TFA) - Initial Postgres schema
-- ============================================================
CREATE EXTENSION IF NOT EXISTS "uuid-ossp";

-- ---------- Lookup / master data ----------
CREATE TABLE lookup_types (
    id              SERIAL PRIMARY KEY,
    code            VARCHAR(50)  NOT NULL UNIQUE,   -- e.g. 'SIZE', 'COLOR', 'PRODUCT_STATUS'
    description     VARCHAR(200)
);

CREATE TABLE lookup_values (
    id              SERIAL PRIMARY KEY,
    lookup_type_id  INT NOT NULL REFERENCES lookup_types(id),
    code            VARCHAR(50)  NOT NULL,          -- e.g. 'S','M','L','XL' or hex code
    label           VARCHAR(100) NOT NULL,
    sort_order      INT DEFAULT 0,
    is_active       BOOLEAN DEFAULT TRUE,
    swatch_hex      VARCHAR(9),                     -- e.g. '#0A0A0A' - only meaningful for COLOR lookup values
    UNIQUE (lookup_type_id, code)
);

CREATE TABLE brands (
    id          SERIAL PRIMARY KEY,
    name        VARCHAR(150) NOT NULL UNIQUE,
    logo_url    VARCHAR(500),
    is_active   BOOLEAN DEFAULT TRUE
);

-- Country / dial-code master data, used by the phone-number input everywhere a phone
-- number is captured or displayed. Only India is seeded for now (see seed data below) -
-- add more rows there to extend the picker, no application code changes needed.
CREATE TABLE countries (
    id          SERIAL PRIMARY KEY,
    iso_code    VARCHAR(2)  NOT NULL UNIQUE,   -- 'IN'
    name        VARCHAR(100) NOT NULL,          -- 'India'
    dial_code   VARCHAR(5)  NOT NULL,           -- '+91'
    flag_emoji  VARCHAR(8),
    is_active   BOOLEAN DEFAULT TRUE,
    sort_order  INT DEFAULT 0
);

CREATE TABLE categories (
    id                SERIAL PRIMARY KEY,
    name              VARCHAR(150) NOT NULL,
    slug              VARCHAR(150) NOT NULL UNIQUE,
    parent_category_id INT REFERENCES categories(id),
    is_active         BOOLEAN DEFAULT TRUE
);

-- ---------- Products ----------
CREATE TABLE products (
    id              UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
    sku             VARCHAR(50) NOT NULL UNIQUE,
    name            VARCHAR(250) NOT NULL,
    slug            VARCHAR(250) NOT NULL UNIQUE,
    description     TEXT,
    brand_id        INT REFERENCES brands(id),
    base_price      NUMERIC(10,2) NOT NULL,
    discount_price  NUMERIC(10,2),
    gst_percent     NUMERIC(5,2) DEFAULT 5,
    is_active       BOOLEAN DEFAULT TRUE,
    created_at      TIMESTAMPTZ DEFAULT now(),
    updated_at      TIMESTAMPTZ DEFAULT now()
);

-- Many-to-many: a product can be tagged with more than one category (e.g. a unisex item
-- tagged as both Men and Women, so it correctly shows up when browsing either).
CREATE TABLE product_categories (
    product_id   UUID NOT NULL REFERENCES products(id) ON DELETE CASCADE,
    category_id  INT  NOT NULL REFERENCES categories(id) ON DELETE CASCADE,
    PRIMARY KEY (product_id, category_id)
);

CREATE TABLE product_images (
    id               SERIAL PRIMARY KEY,
    product_id       UUID NOT NULL REFERENCES products(id) ON DELETE CASCADE,
    image_url        VARCHAR(500) NOT NULL,   -- "detail" crop (1200x1200 square) - product detail page
    card_url         VARCHAR(500) NOT NULL,   -- "card" crop (800x1000, 4:5) - product grid cards
    thumb_url        VARCHAR(500) NOT NULL,   -- "thumb" crop (300x300 square) - gallery strip, admin preview
    color_lookup_id  INT REFERENCES lookup_values(id), -- optional: tags this photo to one color variant
    is_primary       BOOLEAN DEFAULT FALSE,
    sort_order       INT DEFAULT 0
);

-- A variant = one purchasable SKU combination (size + color) with its own stock
CREATE TABLE product_variants (
    id              UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
    product_id      UUID NOT NULL REFERENCES products(id) ON DELETE CASCADE,
    size_lookup_id  INT REFERENCES lookup_values(id),
    color_lookup_id INT REFERENCES lookup_values(id),
    variant_sku     VARCHAR(60) NOT NULL UNIQUE,
    price_override  NUMERIC(10,2),
    stock_qty       INT NOT NULL DEFAULT 0,
    reorder_level   INT NOT NULL DEFAULT 5,
    is_active       BOOLEAN DEFAULT TRUE
);

CREATE TABLE inventory_transactions (
    id              BIGSERIAL PRIMARY KEY,
    variant_id      UUID NOT NULL REFERENCES product_variants(id),
    change_qty      INT NOT NULL,              -- +ve = stock in, -ve = stock out
    reason          VARCHAR(50) NOT NULL,       -- 'PURCHASE_ORDER','SALE','RETURN','ADJUSTMENT'
    reference_id    VARCHAR(100),
    created_by      VARCHAR(150),
    created_at      TIMESTAMPTZ DEFAULT now()
);

-- ---------- Users (public customers) ----------
CREATE TABLE users (
    id                  UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
    email               VARCHAR(200) UNIQUE,        -- optional at signup; phone is the mandatory, OTP-verified identifier
    phone               VARCHAR(20)  NOT NULL UNIQUE,
    full_name           VARCHAR(200),
    email_verified      BOOLEAN DEFAULT FALSE,
    phone_verified      BOOLEAN DEFAULT FALSE,
    password_hash       VARCHAR(300),           -- nullable: OTP-first login, password optional
    created_at          TIMESTAMPTZ DEFAULT now(),
    is_active           BOOLEAN DEFAULT TRUE
);

CREATE TABLE user_addresses (
    id              UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
    user_id         UUID NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    label           VARCHAR(50),                -- 'Home','Work'
    line1           VARCHAR(250) NOT NULL,
    line2           VARCHAR(250),
    city            VARCHAR(100) NOT NULL,
    state           VARCHAR(100) NOT NULL,
    pincode         VARCHAR(12)  NOT NULL,
    country         VARCHAR(100) DEFAULT 'India',
    is_default      BOOLEAN DEFAULT FALSE
);

-- OTP store, shared by email/phone verification and login
CREATE TABLE otp_requests (
    id              UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
    target          VARCHAR(200) NOT NULL,      -- email address or phone number
    channel         VARCHAR(20)  NOT NULL,      -- 'EMAIL','SMS'
    purpose         VARCHAR(30)  NOT NULL,      -- 'LOGIN','VERIFY_EMAIL','VERIFY_PHONE'
    otp_hash        VARCHAR(300) NOT NULL,
    expires_at      TIMESTAMPTZ NOT NULL,
    attempts        INT DEFAULT 0,
    consumed        BOOLEAN DEFAULT FALSE,
    created_at      TIMESTAMPTZ DEFAULT now()
);

-- ---------- Admin users (separate from public users) ----------
CREATE TABLE admin_users (
    id              UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
    username        VARCHAR(100) NOT NULL UNIQUE,
    email           VARCHAR(200) NOT NULL UNIQUE,
    password_hash   VARCHAR(300) NOT NULL,
    role            VARCHAR(30) DEFAULT 'ADMIN',  -- 'SUPERADMIN','ADMIN','INVENTORY_MANAGER'
    is_active       BOOLEAN DEFAULT TRUE,
    last_login_at   TIMESTAMPTZ
);

-- ---------- Coupons / Promo codes ----------
CREATE TABLE coupons (
    id                  SERIAL PRIMARY KEY,
    code                VARCHAR(50) NOT NULL UNIQUE,
    description         VARCHAR(250),
    discount_type       VARCHAR(20) NOT NULL,    -- 'PERCENT','FLAT'
    discount_value      NUMERIC(10,2) NOT NULL,
    max_discount_amount NUMERIC(10,2),
    min_order_amount    NUMERIC(10,2) DEFAULT 0,
    usage_limit_total   INT,
    usage_limit_per_user INT DEFAULT 1,
    valid_from          TIMESTAMPTZ NOT NULL,
    valid_to            TIMESTAMPTZ NOT NULL,
    is_active           BOOLEAN DEFAULT TRUE
);

CREATE TABLE coupon_redemptions (
    id          BIGSERIAL PRIMARY KEY,
    coupon_id   INT NOT NULL REFERENCES coupons(id),
    user_id     UUID NOT NULL REFERENCES users(id),
    order_id    UUID,
    redeemed_at TIMESTAMPTZ DEFAULT now()
);

-- ---------- Cart ----------
CREATE TABLE carts (
    id          UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
    user_id     UUID REFERENCES users(id),        -- null until user logs in (guest cart via session)
    session_id  VARCHAR(100),
    created_at  TIMESTAMPTZ DEFAULT now(),
    updated_at  TIMESTAMPTZ DEFAULT now()
);

CREATE TABLE cart_items (
    id          UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
    cart_id     UUID NOT NULL REFERENCES carts(id) ON DELETE CASCADE,
    variant_id  UUID NOT NULL REFERENCES product_variants(id),
    quantity    INT NOT NULL DEFAULT 1,
    added_at    TIMESTAMPTZ DEFAULT now()
);

-- ---------- Orders ----------
CREATE TABLE orders (
    id                  UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
    order_number        VARCHAR(30) NOT NULL UNIQUE,
    user_id             UUID NOT NULL REFERENCES users(id),
    shipping_address_id UUID NOT NULL REFERENCES user_addresses(id),
    subtotal            NUMERIC(10,2) NOT NULL,
    discount_amount     NUMERIC(10,2) DEFAULT 0,
    coupon_id           INT REFERENCES coupons(id),
    shipping_fee        NUMERIC(10,2) DEFAULT 0,
    tax_amount          NUMERIC(10,2) DEFAULT 0,
    total_amount        NUMERIC(10,2) NOT NULL,
    status              VARCHAR(30) DEFAULT 'PENDING_PAYMENT', -- PENDING_PAYMENT, PAID, PACKED, SHIPPED, DELIVERED, CANCELLED, RETURNED
    payment_status      VARCHAR(30) DEFAULT 'PENDING',         -- PENDING, SUCCESS, FAILED, REFUNDED
    payment_gateway     VARCHAR(30),                            -- 'RAZORPAY','UPI','CASHFREE'
    payment_ref_id      VARCHAR(150),
    placed_at           TIMESTAMPTZ DEFAULT now()
);

CREATE TABLE order_items (
    id          UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
    order_id    UUID NOT NULL REFERENCES orders(id) ON DELETE CASCADE,
    variant_id  UUID NOT NULL REFERENCES product_variants(id),
    product_name_snapshot VARCHAR(250) NOT NULL,
    size_snapshot   VARCHAR(50),
    color_snapshot  VARCHAR(50),
    unit_price  NUMERIC(10,2) NOT NULL,
    quantity    INT NOT NULL,
    line_total  NUMERIC(10,2) NOT NULL
);

CREATE TABLE notification_log (
    id          BIGSERIAL PRIMARY KEY,
    order_id    UUID REFERENCES orders(id),
    channel     VARCHAR(20) NOT NULL,   -- 'EMAIL','SMS'
    recipient   VARCHAR(200) NOT NULL,
    status      VARCHAR(20) NOT NULL,   -- 'SENT','FAILED'
    sent_at     TIMESTAMPTZ DEFAULT now()
);

-- ---------- Seed: lookup types ----------
INSERT INTO lookup_types (code, description) VALUES
 ('SIZE','Clothing sizes'),
 ('COLOR','Product colors'),
 ('ORDER_STATUS','Order lifecycle status');

INSERT INTO lookup_values (lookup_type_id, code, label, sort_order)
SELECT id, v.code, v.label, v.sort_order FROM lookup_types, (VALUES
 ('XS','Extra Small',1),('S','Small',2),('M','Medium',3),
 ('L','Large',4),('XL','Extra Large',5),('XXL','Double XL',6)
) AS v(code,label,sort_order)
WHERE lookup_types.code = 'SIZE';

CREATE INDEX idx_product_categories_category ON product_categories(category_id);
CREATE INDEX idx_product_categories_product ON product_categories(product_id);
CREATE INDEX idx_variants_product ON product_variants(product_id);
CREATE INDEX idx_orders_user ON orders(user_id);
CREATE INDEX idx_otp_target ON otp_requests(target, purpose);
# The Auth Fit — API

Backend for **The Auth Fit (TFA)**, an e-commerce store for apparel. ASP.NET Core 8 Web API
over PostgreSQL, with phone-OTP customer auth, a separate admin auth scheme, Razorpay
payments, a Refer & Earn affiliate program, and Shiprocket shipping automation.

The matching Angular frontend lives in a separate repository.

---

## Tech stack

- **ASP.NET Core 8** Web API
- **EF Core 8** + `EFCore.NamingConventions` (maps PascalCase C# properties to snake_case
  Postgres columns — e.g. `BasePrice` → `base_price`)
- **PostgreSQL** via Npgsql
- **Two independent JWT schemes** — "Customer" and "Admin" — each signed with its own secret,
  so a customer token can never satisfy an admin-only endpoint and vice versa
- **Razorpay** for payments
- **MSG91** for SMS OTP
- **Shiprocket** for shipment creation, courier assignment, and delivery tracking

## Getting started

### Prerequisites
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- PostgreSQL (local install or a hosted instance)
- A Razorpay account (test mode keys are enough for development)
- An MSG91 account (for SMS OTP) — or set `Sms:LogOnly: true` to log OTPs to the console
  instead of actually sending SMS, for local development
- A Shiprocket account (only needed if you're testing the shipping integration)

### Setup

1. Clone the repo and restore packages:
   ```
   dotnet restore
   ```

2. Create your local config: copy `TheAuthFit.API/appsettings.json.example` to
   `TheAuthFit.API/appsettings.json` and fill in every `REPLACE_ME`. **This file is
   git-ignored and must never be committed** — see [Secrets](#secrets--configuration) below.

3. Create the database and run every migration in `TheAuthFit.API/Data/Migrations/`, in
   order, against it (001 through the highest-numbered file). They're plain `.sql` files —
   run them with `psql`, pgAdmin's query tool, or any Postgres client. There's no automated
   migration runner yet; each one is additive and safe to run once, in sequence.

4. Run the API:
   ```
   cd TheAuthFit.API
   dotnet run
   ```
   Swagger UI is available at `/swagger` in development.

## Secrets & configuration

`appsettings.json` is **git-ignored on purpose** — it holds live secrets (DB credentials,
JWT signing keys, Razorpay/MSG91/Shiprocket credentials, the bank-detail encryption key).
`appsettings.json.example` is the committed template with placeholders; always copy from
that rather than reconstructing the shape by hand.

| Section | Key | What it's for |
|---|---|---|
| `ConnectionStrings` | `Default` | Postgres connection string |
| `Jwt` | `Issuer`, `Audience` | Shared between both token schemes |
| `Jwt` | `CustomerSecret`, `AdminSecret` | **Must be different** random strings (32+ chars) — this is what keeps a customer token from ever passing an admin-only check |
| `Otp` | `LengthDigits`, `ExpiryMinutes`, `MaxAttempts` | Login/verification OTP behavior |
| `Email` | SMTP settings | Order confirmation emails, etc. |
| `Sms` | `Provider`, `AuthKey`, `LogOnly`, `Templates` | MSG91 config for OTP + order-confirmation SMS. `LogOnly: true` skips real sends |
| `Razorpay` | `KeyId`, `KeySecret`, `WebhookSecret` | Payment gateway. Test-mode keys start with `rzp_test_` |
| `Cors` | `PublicOrigins`, `AdminOrigins` | Allowed origins for the storefront / admin frontend |
| `Referrals` | `BankEncryptionKey` | Base64, 32 random bytes (`openssl rand -base64 32`) — AES-256-GCM key used to encrypt referrers' bank account numbers at rest. **Changing this key makes any previously-saved bank details undecryptable** |
| `Referrals` | `StorefrontBaseUrl` | Used to build the shareable `?ref=CODE` link shown on the Refer & Earn page |
| `Shiprocket` | `ApiEmail`, `ApiPassword` | Shiprocket API login (create a dedicated API user in Shiprocket rather than using your main login) |
| `Shiprocket` | `PickupLocation` | Must exactly match a pickup location nickname already configured in your Shiprocket account |
| `Shiprocket` | `WebhookToken` | Random shared secret (`openssl rand -hex 24`) — sent as the `X-Webhook-Token` header by Shiprocket's webhook, verified by `WebhooksController` |

If a secret is ever accidentally committed, rotate it immediately (don't just delete it from
a later commit — it's still in git history) and clean the repo's history or recreate it.

## Project structure

```
TheAuthFit.API/
  Controllers/              Public API endpoints (customer-facing)
    Admin/                  Admin-only endpoints (AdminOnly policy)
  Models/Entities.cs        All EF Core entities, single file
  DTOs/Dtos.cs               Request/response records, single file
  Data/
    ApplicationDbContext.cs  EF Core DbContext + table/FK mapping
    Migrations/              Hand-written, numbered .sql migrations (run manually, in order)
  Services/                  Business logic that isn't a simple CRUD controller action
  Properties/                launchSettings.json etc.
  wwwroot/uploads/           Product images (git-ignored)
```

### Controllers

| Controller | Route prefix | Auth | Purpose |
|---|---|---|---|
| `AuthController` | `api/auth` | — | Phone-OTP signup/login, token issuance |
| `ProfileController` | `api/profile` | Customer | Edit name/email/gender |
| `ProductsController` | `api/products` | — | Catalog browsing, search, product detail |
| `CartController` | `api/cart` | — (session-based) | Guest + logged-in cart |
| `OrdersController` | `api/orders` | Customer | Quote, checkout, Razorpay payment verification, address book, order history/tracking, referral-commission creation |
| `ReturnsController` | `api/returns` | Customer | Request a return on a delivered item |
| `ReviewsController` | `api/reviews` | Customer | Product reviews with photo uploads |
| `ReferralsController` | `api/referrals` | Customer | Refer & Earn: own code/link, bank details, earnings |
| `LookupController` | `api/lookup` | — | Sizes, colors, countries, etc. |
| `WebhooksController` | `api/webhooks/shiprocket` | Shared-secret header | Shiprocket courier-scan callbacks → auto status updates |
| `AdminAuthController` | `api/admin/auth` | — | Admin login |
| `Admin/AdminProductsController` | `api/admin/products` | Admin | Product + variant CRUD |
| `Admin/AdminInventoryController` | `api/admin/inventory` | Admin | Stock adjustments |
| `Admin/AdminCouponsController` | `api/admin/coupons` | Admin | Coupon CRUD |
| `Admin/AdminOrdersController` | `api/admin/orders` | Admin | Order list/detail, status updates (triggers Shiprocket shipment creation on "Packed") |
| `Admin/AdminReturnsController` | `api/admin/returns` | Admin | Approve/reject return requests |
| `Admin/AdminReviewsController` | `api/admin/reviews` | Admin | Moderate reviews |
| `Admin/AdminReferralsController` | `api/admin/referrals` | Admin | View commissions, see referrer bank details, mark paid |
| `Admin/AdminLookupController` | `api/admin/lookup` | Admin | Manage lookup values (sizes/colors/etc.) |
| `Admin/AdminUploadsController` | `api/admin/uploads` | Admin | Product image upload |

## Key features

### Auth
Two separate, independently-secreted JWT schemes. Customers verify via phone OTP (no
password required, though an optional password is supported); admins log in with
username/password against `AdminUser`. A `CustomerOnly` / `AdminOnly` authorization policy
guards each side.

### Checkout & payments
Cart → address → Razorpay order creation → payment → `VerifyPayment` confirms the payment
signature, decrements stock, redeems any coupon, and (if a referral code was present)
records a pending commission. Coupons and a first-order discount are supported.

### Returns
A shopper can request a return on a delivered item; admin approves/rejects from the
`Admin/AdminReturnsController`. An approved return also cancels any pending referral
commission tied to that order.

### Refer & Earn (affiliate program)
Every customer can generate one personal referral code (lazily, first time they open the
page) and share a `?ref=CODE` link. If a buyer checks out with that code (or it's been
captured client-side within the last 7 days), and the order's **subtotal exceeds ₹1,000**,
the referrer earns a flat **5% commission** once the order is marked Delivered and a further
**7-day grace period** (matching the return window) has passed. Payouts are manual and
admin-approved — admin views the referrer's encrypted bank details (AES-256-GCM, decrypted
only on demand) and marks the commission paid with a payout reference. Self-referral is
blocked by matching account, phone number, *and* email between buyer and referrer. A
cancelled or returned order automatically cancels its commission, flagging it for clawback
if it had already been paid out.

### Shipping (Shiprocket)
When admin marks an order **"Packed"**, the backend automatically creates the order in
Shiprocket, assigns a courier + AWB, and schedules pickup — no manual work in Shiprocket's
own dashboard. From then on, Shiprocket's webhook (`POST /api/webhooks/shiprocket`,
verified by the `X-Webhook-Token` header) pushes courier-scan events back, which
automatically advance the order to Shipped / Delivered / Returned / Cancelled as they
happen. The webhook needs a public HTTPS URL, so it only becomes live once the API is
deployed — register it in Shiprocket under Settings → API → Configure → Webhook.

## Database migrations

Hand-written, numbered SQL files in `Data/Migrations/`, run manually and in order against a
fresh (or existing) database — there's no automated migration runner. Current sequence:

| File | Adds |
|---|---|
| `001_init.sql` | Core schema: products, variants, users, orders, carts, coupons, etc. |
| `002_seed.sql` | Seed data (lookup values, countries, etc.) |
| `003_returns.sql` | Return requests |
| `004_order_tracking.sql` | Courier/tracking fields on orders |
| `005_reviews.sql` | Product reviews + review images |
| `006_profile.sql` | Profile fields (gender) |
| `007_first10_coupon.sql` | First-order discount coupon |
| `008_referrals.sql` | Refer & Earn: referral codes, bank details, commission records |
| `009_shiprocket.sql` | Shiprocket order/shipment correlation ids on orders |

## Deployment notes

Not yet deployed. Planned: host the API + a managed PostgreSQL instance on Render, with all
of `appsettings.json`'s values set as environment variables there instead of a committed
file, and point a custom domain (via CNAME in the domain registrar's DNS panel) at it. The
Shiprocket webhook and `Referrals:StorefrontBaseUrl` both need updating to the real domain
once deployed — they currently point at `localhost`.

namespace Restock.Domain.Enums;

// Each enum mirrors a PostgreSQL enum type from db/01_schema.sql.
// Member ORDER must match the database: the first member is the CLR default,
// and it is also the column default in the database ('pending', 'draft', ...).
// Npgsql maps PascalCase <-> snake_case labels (PartiallyPaid <-> partially_paid).
// EnumMappingTests fails the build if the two drift apart.
//
// Values marked "Reserved" exist in the schema but are not produced by the current API.

/// <summary>What a company does on the marketplace.</summary>
public enum CompanyType
{
    /// <summary>Sells: manages products, prices and stock, and fulfils orders.</summary>
    Distributor,

    /// <summary>Buys: orders from the distributors it has partnerships with.</summary>
    Retailer,

    /// <summary>Both sells and buys.</summary>
    Both,

    /// <summary>The marketplace operator. Created at startup, never registered. Added last (db/03), matching ALTER TYPE ... ADD VALUE.</summary>
    Platform,
}

/// <summary>A company's moderation status.</summary>
public enum CompanyStatus
{
    /// <summary>Registered and awaiting a platform administrator's decision. Users can sign in but not trade.</summary>
    Pending,

    /// <summary>Approved; can trade.</summary>
    Active,

    /// <summary>Trading is stopped by a platform administrator; users cannot sign in.</summary>
    Suspended,

    /// <summary>The registration was refused; users cannot sign in.</summary>
    Rejected,
}

/// <summary>The status of a trading relationship between a distributor and a retailer.</summary>
public enum PartnershipStatus
{
    /// <summary>Requested by the retailer; awaiting the distributor.</summary>
    Pending,

    /// <summary>The retailer can order, at the terms the distributor set.</summary>
    Approved,

    /// <summary>The distributor refused. The retailer may request again.</summary>
    Rejected,

    /// <summary>Trading is paused by the distributor; history is kept.</summary>
    Suspended,
}

/// <summary>Why a refresh token stopped being valid.</summary>
public enum RevokeReason
{
    /// <summary>Exchanged for its successor during a refresh. The normal case.</summary>
    Rotated,

    /// <summary>The user signed out of this session, or out of this device from another one.</summary>
    Logout,

    /// <summary>The user signed out everywhere.</summary>
    LogoutAll,

    /// <summary>A token that was already rotated was presented again, suggesting it was stolen. The whole session was ended.</summary>
    ReuseDetected,

    /// <summary>The user's password was changed or reset.</summary>
    PasswordChanged,

    /// <summary>Ended by an administrator: the user was deactivated or deleted, or the company was suspended or rejected.</summary>
    AdminRevoked,
}

/// <summary>What a single-use emailed token is for.</summary>
public enum AccountTokenPurpose
{
    /// <summary>Confirms that the user owns their email address.</summary>
    EmailVerification,

    /// <summary>Lets the user set a new password.</summary>
    PasswordReset,

    /// <summary>Lets an invited colleague set their first password.</summary>
    Invitation,
}

/// <summary>The unit a product is sold and counted in.</summary>
public enum UnitOfMeasure
{
    /// <summary>Pieces. Countable: ordered in whole numbers.</summary>
    Pcs,

    /// <summary>Kilograms.</summary>
    Kg,

    /// <summary>Grams.</summary>
    G,

    /// <summary>Litres.</summary>
    L,

    /// <summary>Millilitres.</summary>
    Ml,

    /// <summary>Metres.</summary>
    M,

    /// <summary>Packs. Countable: ordered in whole numbers.</summary>
    Pack,

    /// <summary>Cases. Countable: ordered in whole numbers.</summary>
    Case,
}

/// <summary>The lifecycle of a cart.</summary>
public enum CartStatus
{
    /// <summary>Being filled. Each user has at most one active cart per distributor.</summary>
    Active,

    /// <summary>Checked out; the order was created from it.</summary>
    Converted,

    /// <summary>Reserved for carts left unused.</summary>
    Abandoned,
}

/// <summary>The fulfilment status of an order. See <c>OrderWorkflow</c> for the allowed transitions.</summary>
public enum OrderStatus
{
    /// <summary>Reserved. Checkout creates orders directly in <see cref="Placed"/>.</summary>
    Draft,

    /// <summary>Placed by the retailer; stock is reserved. Awaiting the distributor.</summary>
    Placed,

    /// <summary>Accepted by the distributor.</summary>
    Confirmed,

    /// <summary>Being picked and packed.</summary>
    Preparing,

    /// <summary>Left the warehouse: reserved stock was removed from on-hand stock.</summary>
    Shipped,

    /// <summary>Received by the retailer. The payment term starts.</summary>
    Delivered,

    /// <summary>Cancelled by the retailer (before confirmation) or the distributor (before shipping). Reserved stock was released.</summary>
    Cancelled,

    /// <summary>Declined by the distributor before confirmation. Reserved stock was released.</summary>
    Rejected,
}

/// <summary>Whether an order has been paid.</summary>
public enum PaymentStatus
{
    /// <summary>Nothing has been paid.</summary>
    Unpaid,

    /// <summary>Part of the total has been paid.</summary>
    PartiallyPaid,

    /// <summary>The total has been paid in full.</summary>
    Paid,

    /// <summary>The due date passed with a balance outstanding. Set by a background job; cleared only by full payment.</summary>
    Overdue,

    /// <summary>Reserved for refunded orders.</summary>
    Refunded,
}

/// <summary>How a payment was made.</summary>
public enum PaymentMethod
{
    /// <summary>A bank transfer.</summary>
    BankTransfer,

    /// <summary>Cash.</summary>
    Cash,

    /// <summary>A card payment.</summary>
    Card,

    /// <summary>Settled against credit, for example a credit note.</summary>
    Credit,
}

/// <summary>The lifecycle of an RS.ge waybill.</summary>
public enum WaybillStatus
{
    /// <summary>Saved locally; RS.ge has not answered yet.</summary>
    Draft,

    /// <summary>Registered at RS.ge, which assigned its internal ID.</summary>
    Created,

    /// <summary>Activated: the goods are in transit and the waybill has its official number.</summary>
    Activated,

    /// <summary>Closed: the goods arrived.</summary>
    Closed,

    /// <summary>Cancelled, locally or at RS.ge.</summary>
    Cancelled,

    /// <summary>RS.ge refused the waybill. Does not block a corrected new attempt.</summary>
    Failed,
}

/// <summary>An external system a company can connect.</summary>
public enum IntegrationProvider
{
    /// <summary>RS.ge, the Georgian Revenue Service: electronic waybills.</summary>
    RsGe,

    /// <summary>FINA accounting and ERP.</summary>
    Fina,

    /// <summary>Optimo ERP.</summary>
    Optimo,

    /// <summary>Another system, without a built-in connector.</summary>
    Other,
}

/// <summary>What an ERP sync imports.</summary>
public enum SyncEntity
{
    /// <summary>The product catalog, matched by ERP ID, or by SKU for products not linked yet.</summary>
    Products,

    /// <summary>Stock levels per warehouse.</summary>
    Stock,

    /// <summary>Prices, written to a price list.</summary>
    Prices,

    /// <summary>Reserved; not supported yet.</summary>
    Partners,

    /// <summary>Reserved; not supported yet.</summary>
    Invoices,
}

/// <summary>The outcome of an ERP sync run.</summary>
public enum SyncStatus
{
    /// <summary>Queued or in progress.</summary>
    Running,

    /// <summary>Every record was imported.</summary>
    Success,

    /// <summary>Nothing was imported: the run stopped with an error, or every record failed.</summary>
    Failed,

    /// <summary>Finished, but some records failed; see the run's counts and notes.</summary>
    Partial,
}

/// <summary>
/// A language the platform is offered in. A user's language decides the language of their emails
/// and notifications. Added in db/04 as <c>ui_language</c>.
/// </summary>
public enum Language
{
    /// <summary>Georgian, the default.</summary>
    Ka,

    /// <summary>English.</summary>
    En,
}

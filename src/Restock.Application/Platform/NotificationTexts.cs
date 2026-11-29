using Restock.Application.Common;
using Restock.Domain.Enums;

namespace Restock.Application.Platform;

/// <summary>
/// The title and body of a notification, in every language. The notifier stores each recipient's
/// copy in that recipient's language.
/// </summary>
/// <param name="Title">The one-line summary.</param>
/// <param name="Body">Optional details: generated text, or a person's own words passed through as written.</param>
internal sealed record NotificationText(LocalizedText Title, LocalizedText? Body = null);

/// <summary>
/// The wording of every notification, kept in one place so both languages stay in step. Names,
/// numbers and amounts are inserted as they are; a person's own words (a reason, a note, an error
/// from an ERP) are passed through untranslated with <see cref="LocalizedText.Verbatim"/>.
/// </summary>
internal static class NotificationTexts
{
    // ------------------------------------------------------------- companies
    public static NotificationText CompanyApproved(string? reason) => new(
        new("თქვენი კომპანია დამტკიცდა — შეგიძლიათ ვაჭრობის დაწყება", "Your company is approved - you can start trading"),
        LocalizedText.Verbatim(reason));

    public static NotificationText CompanyRejected(string? reason) => new(
        new("თქვენი რეგისტრაცია არ დამტკიცდა", "Your registration was not approved"),
        LocalizedText.Verbatim(reason));

    public static NotificationText CompanySuspended(string? reason) => new(
        new("თქვენი კომპანიის ანგარიში შეჩერებულია", "Your company has been suspended"),
        LocalizedText.Verbatim(reason));

    // ---------------------------------------------------------- partnerships
    public static NotificationText PartnershipRequested(string retailer, string? note) => new(
        new($"კომპანია „{retailer}“ გიგზავნით თანამშრომლობის მოთხოვნას", $"{retailer} wants to order from you"),
        LocalizedText.Verbatim(note));

    public static NotificationText PartnershipApproved(string distributor) => new(
        new($"კომპანიამ „{distributor}“ დაამტკიცა თანამშრომლობა — უკვე შეგიძლიათ შეკვეთა",
            $"{distributor} approved your partnership - you can order now"));

    public static NotificationText PartnershipRejected(string distributor, string? reason) => new(
        new($"კომპანიამ „{distributor}“ უარყო თანამშრომლობის მოთხოვნა", $"{distributor} rejected your partnership"),
        LocalizedText.Verbatim(reason));

    public static NotificationText PartnershipSuspended(string distributor, string? reason) => new(
        new($"კომპანიამ „{distributor}“ შეაჩერა თანამშრომლობა", $"{distributor} suspended your partnership"),
        LocalizedText.Verbatim(reason));

    // ---------------------------------------------------------------- orders
    public static NotificationText OrderPlaced(string orderNumber, string shop, decimal total, int lines) => new(
        new($"ახალი შეკვეთა {orderNumber} — {shop}", $"New order {orderNumber} from {shop}"),
        new($"{Text.Gel(total, Language.Ka)}, {lines} პოზიცია", $"{Text.Gel(total, Language.En)}, {lines} line(s)"));

    public static NotificationText OrderStatusChanged(string orderNumber, OrderStatus status, string? note) => new(
        new($"შეკვეთა {orderNumber} {Georgian(status)}", $"Order {orderNumber} is {status.ToString().ToLowerInvariant()}"),
        LocalizedText.Verbatim(note));

    public static NotificationText PaymentRecorded(string orderNumber, decimal amount) => new(
        new($"შეკვეთისთვის {orderNumber} მიღებულია გადახდა: {Text.Gel(amount, Language.Ka)}",
            $"Payment of {Text.Gel(amount, Language.En)} received for {orderNumber}"));

    public static NotificationText PaymentOverdueForSeller(string orderNumber, DateOnly? dueDate, decimal total) => new(
        new($"შეკვეთის {orderNumber} გადახდის ვადა გადაცილებულია", $"Order {orderNumber} is overdue"),
        new($"ვადა: {Text.Date(dueDate)}, {Text.Gel(total, Language.Ka)}", $"Due {Text.Date(dueDate)}, {Text.Gel(total, Language.En)}"));

    public static NotificationText PaymentOverdueForBuyer(string orderNumber, DateOnly? dueDate) => new(
        new($"შეკვეთის {orderNumber} გადახდის ვადა გავიდა", $"Payment for {orderNumber} is overdue"),
        new($"გადახდის ბოლო ვადა იყო {Text.Date(dueDate)}.", $"It was due {Text.Date(dueDate)}."));

    public static NotificationText WaybillActivated(string? waybillNumber, string orderNumber) => new(
        new($"ზედნადები {waybillNumber} გაიცა შეკვეთისთვის {orderNumber}", $"Waybill {waybillNumber} issued for {orderNumber}"),
        new("საქონელი გზაშია.", "The goods are on their way."));

    // ---------------------------------------------------------- integrations
    public static NotificationText SyncFailed(SyncEntity entity, string error) => new(
        new($"{Georgian(entity)} სინქრონიზაცია ვერ მოხერხდა", $"{entity} sync failed"),
        LocalizedText.Verbatim(error));

    // No default arm, on purpose: a member added to the enum later is reported as a non-exhaustive
    // switch (CS8509), which this build treats as an error, so it cannot ship untranslated.
    // CS8524 (values outside the named members) is silenced: the database only stores named ones.
#pragma warning disable CS8524
    private static string Georgian(OrderStatus status) => status switch
    {
        OrderStatus.Draft => "მონახაზია",
        OrderStatus.Placed => "განთავსებულია",
        OrderStatus.Confirmed => "დადასტურებულია",
        OrderStatus.Preparing => "მზადდება",
        OrderStatus.Shipped => "გაგზავნილია",
        OrderStatus.Delivered => "მიწოდებულია",
        OrderStatus.Cancelled => "გაუქმებულია",
        OrderStatus.Rejected => "უარყოფილია",
    };

    private static string Georgian(SyncEntity entity) => entity switch
    {
        SyncEntity.Products => "პროდუქტების",
        SyncEntity.Stock => "ნაშთების",
        SyncEntity.Prices => "ფასების",
        SyncEntity.Partners => "პარტნიორების",
        SyncEntity.Invoices => "ინვოისების",
    };
#pragma warning restore CS8524
}

using Restock.Application.Common;
using Restock.Domain.Enums;

namespace Restock.Application.Auth;

/// <summary>A rendered email: what <c>IEmailSender.SendAsync</c> needs besides the address.</summary>
/// <param name="Subject">The subject line.</param>
/// <param name="Body">The plain-text body.</param>
internal sealed record EmailContent(string Subject, string Body);

/// <summary>
/// The account emails in every language. Each is written in the recipient's language
/// (<c>users.preferred_language</c>), since the recipient is not in the app when it is sent.
/// </summary>
internal static class AccountEmails
{
    /// <summary>Asks a new user to confirm their address. The link is valid for 24 hours.</summary>
    public static EmailContent ConfirmEmail(Language language, string firstName, string link) => Render(language,
        new LocalizedText("დაადასტურეთ ელ-ფოსტა Restock-ზე", "Confirm your email for Restock"),
        new LocalizedText(
            $"გამარჯობა, {firstName}!\n\nდაადასტურეთ თქვენი ელ-ფოსტის მისამართი (ბმული მოქმედებს 24 საათი):\n{link}\n",
            $"Hello {firstName},\n\nConfirm your email address (valid for 24 hours):\n{link}\n"));

    /// <summary>Sends a password-reset link. The link is valid for 1 hour.</summary>
    public static EmailContent ResetPassword(Language language, string firstName, string link) => Render(language,
        new LocalizedText("Restock-ის პაროლის აღდგენა", "Reset your Restock password"),
        new LocalizedText(
            $"გამარჯობა, {firstName}!\n\nმოთხოვნილია თქვენი პაროლის აღდგენა. თუ ეს თქვენ იყავით, გამოიყენეთ ეს ბმული " +
            $"(მოქმედებს 1 საათი):\n{link}\n\nთუ ეს თქვენ არ იყავით, უგულებელყავით ეს წერილი; თქვენი პაროლი არ შეიცვლება.\n",
            $"Hello {firstName},\n\nSomeone asked to reset your password. If it was you, use this link (valid for 1 hour):\n" +
            $"{link}\n\nIf it was not you, ignore this email; your password stays the same.\n"));

    /// <summary>Invites a colleague to the company. The link is valid for 7 days.</summary>
    public static EmailContent Invitation(Language language, string firstName, string company, string link) => Render(language,
        new LocalizedText($"მოწვევა კომპანიის „{company}“ გუნდში — Restock", $"You're invited to {company} on Restock"),
        new LocalizedText(
            $"გამარჯობა, {firstName}!\n\nთქვენ მოგიწვიეს კომპანიის „{company}“ გუნდში Restock-ზე.\n" +
            $"დააყენეთ პაროლი აქ (ბმული მოქმედებს 7 დღე):\n{link}\n",
            $"Hello {firstName},\n\nYou have been invited to join {company} on Restock.\n" +
            $"Set your password here (valid for 7 days):\n{link}\n"));

    private static EmailContent Render(Language language, LocalizedText subject, LocalizedText body) =>
        new(subject.In(language), body.In(language));
}

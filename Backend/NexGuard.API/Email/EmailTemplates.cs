using System.Net;

namespace NexGuard.API.Email;

/// <summary>Plain, dependency-free templates. Every dynamic value is HTML-encoded in the HTML part.</summary>
public static class EmailTemplates
{
    private static string Duration(int minutes) =>
        minutes % 60 == 0 ? $"{minutes / 60} hour{(minutes == 60 ? "" : "s")}" : $"{minutes} minutes";

    public static (string Subject, string Html, string Text) VerifyEmail(string displayName, string link, int validMinutes)
    {
        var name = WebUtility.HtmlEncode(displayName);
        var href = WebUtility.HtmlEncode(link);
        var html = $"""
            <div style="font-family:system-ui,-apple-system,Segoe UI,sans-serif;max-width:480px;margin:auto;color:#111">
              <h2 style="margin:0 0 12px">Confirm your email</h2>
              <p>Hi {name},</p>
              <p>Welcome to NexGuard. Confirm your email address to activate your account.</p>
              <p style="margin:24px 0"><a href="{href}" style="background:#2563eb;color:#fff;padding:10px 18px;border-radius:6px;text-decoration:none">Verify email</a></p>
              <p style="font-size:13px;color:#555">Or paste this link into your browser:<br>{href}</p>
              <p style="font-size:13px;color:#555">The link works once and expires in {Duration(validMinutes)}. If you did not create an account, ignore this email.</p>
            </div>
            """;
        var text = $"Hi {displayName},\n\nWelcome to NexGuard. Confirm your email address to activate your account:\n\n{link}\n\n" +
                   $"The link works once and expires in {Duration(validMinutes)}. If you did not create an account, ignore this email.\n";
        return ("Confirm your NexGuard email", html, text);
    }

    public static (string Subject, string Html, string Text) ResetPassword(string displayName, string link, int validMinutes)
    {
        var name = WebUtility.HtmlEncode(displayName);
        var href = WebUtility.HtmlEncode(link);
        var html = $"""
            <div style="font-family:system-ui,-apple-system,Segoe UI,sans-serif;max-width:480px;margin:auto;color:#111">
              <h2 style="margin:0 0 12px">Reset your password</h2>
              <p>Hi {name},</p>
              <p>We received a request to reset your NexGuard password.</p>
              <p style="margin:24px 0"><a href="{href}" style="background:#2563eb;color:#fff;padding:10px 18px;border-radius:6px;text-decoration:none">Choose a new password</a></p>
              <p style="font-size:13px;color:#555">Or paste this link into your browser:<br>{href}</p>
              <p style="font-size:13px;color:#555">The link works once and expires in {Duration(validMinutes)}. If you did not ask for this, ignore this email: your password stays the same.</p>
            </div>
            """;
        var text = $"Hi {displayName},\n\nWe received a request to reset your NexGuard password. Choose a new one here:\n\n{link}\n\n" +
                   $"The link works once and expires in {Duration(validMinutes)}. If you did not ask for this, ignore this email: your password stays the same.\n";
        return ("Reset your NexGuard password", html, text);
    }

    public static (string Subject, string Html, string Text) Invitation(string organizationName, string inviterName, string role, string link, int validDays)
    {
        var org = WebUtility.HtmlEncode(organizationName);
        var inviter = WebUtility.HtmlEncode(inviterName);
        var roleHtml = WebUtility.HtmlEncode(role);
        var href = WebUtility.HtmlEncode(link);
        var days = $"{validDays} day{(validDays == 1 ? "" : "s")}";
        var html = $"""
            <div style="font-family:system-ui,-apple-system,Segoe UI,sans-serif;max-width:480px;margin:auto;color:#111">
              <h2 style="margin:0 0 12px">You’re invited to {org}</h2>
              <p>{inviter} invited you to join <b>{org}</b> on NexGuard as <b>{roleHtml}</b>.</p>
              <p style="margin:24px 0"><a href="{href}" style="background:#2563eb;color:#fff;padding:10px 18px;border-radius:6px;text-decoration:none">Accept invitation</a></p>
              <p style="font-size:13px;color:#555">Or paste this link into your browser:<br>{href}</p>
              <p style="font-size:13px;color:#555">The invitation can be used once and expires in {days}. If you were not expecting it, ignore this email.</p>
            </div>
            """;
        var text = $"{inviterName} invited you to join {organizationName} on NexGuard as {role}.\n\nAccept the invitation:\n\n{link}\n\n" +
                   $"The invitation can be used once and expires in {days}. If you were not expecting it, ignore this email.\n";
        return ($"Join {organizationName.ReplaceLineEndings(" ")} on NexGuard", html, text);
    }
}

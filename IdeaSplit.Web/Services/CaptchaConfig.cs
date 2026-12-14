namespace IdeaSplit.Web.Services;

/// <summary>
/// The Cloudflare Turnstile site key, written into appsettings.json by the deploy workflow. When set, sign-in,
/// sign-up and password reset show the check and send its token to Supabase.
/// </summary>
public sealed record CaptchaConfig(string SiteKey)
{
    public bool IsEnabled => !string.IsNullOrWhiteSpace(SiteKey);
}

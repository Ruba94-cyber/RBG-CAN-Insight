namespace RbgCanInsight.Analysis;

/// <summary>When the short welcome window opens on its own: only on the first launch (the existing
/// "onboarding shown" setting is reused, so installs that already saw the old tour never get it again).</summary>
public static class WelcomePolicy
{
    public static bool ShouldShowOnStartup(bool onboardingShown) => !onboardingShown;
}

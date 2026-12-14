using Windows.Security.Credentials.UI;

namespace CameraFinder.App;

/// <summary>
/// Saved passwords are never shown without the person at the laptop proving it is them: Windows Hello (face,
/// fingerprint) or the Windows PIN, through Windows itself. Once unlocked, passwords can be shown for a few minutes.
/// </summary>
internal static class VaultGate
{
    public static readonly TimeSpan UnlockedFor = TimeSpan.FromMinutes(5);
    private static DateTime _unlockedUntil;

    public static bool IsUnlocked => DateTime.Now < _unlockedUntil;

    public static void Lock() => _unlockedUntil = default;

    /// <summary>Asks Windows to check the person (Hello or PIN). False when they cancel or the laptop has neither set up.</summary>
    public static async Task<bool> UnlockAsync(IWin32Window owner, string why)
    {
        if (IsUnlocked) return true;
        try
        {
            var availability = await UserConsentVerifier.CheckAvailabilityAsync();
            if (availability != UserConsentVerifierAvailability.Available)
            {
                MessageBox.Show(owner, availability switch
                {
                    UserConsentVerifierAvailability.NotConfiguredForUser => "Set up a Windows PIN or Windows Hello (Settings → Accounts → Sign-in options) to view saved passwords.",
                    UserConsentVerifierAvailability.DisabledByPolicy => "Your organization has turned off Windows Hello on this laptop, so saved passwords cannot be shown.",
                    _ => "Windows Hello or a PIN is needed to view saved passwords, and it is not available on this laptop.",
                }, "Saved passwords", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            var result = await UserConsentVerifier.RequestVerificationAsync(why);
            if (result != UserConsentVerificationResult.Verified) return false;
            _unlockedUntil = DateTime.Now + UnlockedFor;
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, "Windows could not check who you are: " + ex.Message, "Saved passwords", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
    }
}

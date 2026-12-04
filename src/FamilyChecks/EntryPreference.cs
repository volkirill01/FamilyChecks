namespace FamilyChecks;

/// <summary>Remembers entry into the app independently of Firebase's saved session.</summary>
internal static class EntryPreference
{
    private const string ModeKey = "entry-mode";

    public static bool HasChosenMode => Preferences.Default.Get(ModeKey, "") is "local" or "account";
    public static void UseLocal() => Preferences.Default.Set(ModeKey, "local");
    public static void UseAccount() => Preferences.Default.Set(ModeKey, "account");

    public static bool RestoreAccount()
    {
#if ANDROID
        if (Plugin.Firebase.Auth.CrossFirebaseAuth.Current.CurrentUser is not null)
        {
            UseAccount();
            return true;
        }
#endif
        return false;
    }
}

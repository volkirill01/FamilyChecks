using AndroidX.Fragment.App;

namespace FamilyChecks;

/// <summary>MAUI modal pages have their own windows, styled after the dialog resumes.</summary>
internal sealed class SystemBarFragmentCallbacks : FragmentManager.FragmentLifecycleCallbacks
{
    public override void OnFragmentResumed(FragmentManager manager, Fragment fragment)
    {
        base.OnFragmentResumed(manager, fragment);
        MainThread.BeginInvokeOnMainThread(SystemBarTheme.Apply);
    }
}

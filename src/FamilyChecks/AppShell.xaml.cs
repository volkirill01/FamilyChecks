namespace FamilyChecks;

public partial class AppShell : Shell
{
	public AppShell()
	{
		InitializeComponent();
		if (EntryPreference.HasChosenMode)
			CurrentItem = Items[1];
	}
}

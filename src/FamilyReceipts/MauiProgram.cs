using Microsoft.Extensions.Logging;
#if ANDROID
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.LifecycleEvents;
using Plugin.Firebase.Auth;
using Plugin.Firebase.Core.Platforms.Android;
#endif

namespace FamilyReceipts;

public static class MauiProgram
{
	public static MauiApp CreateMauiApp()
	{
		var builder = MauiApp.CreateBuilder();
		builder
			.UseMauiApp<App>()
			.ConfigureFonts(fonts =>
			{
				fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
				fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
			});

#if ANDROID
		builder.ConfigureLifecycleEvents(events =>
		{
			events.AddAndroid(android => android.OnCreate((activity, _) =>
				CrossFirebase.Initialize(activity, () => Platform.CurrentActivity!)));
		});
		builder.Services.AddSingleton(_ => CrossFirebaseAuth.Current!);
#endif

#if DEBUG
		builder.Logging.AddDebug();
#endif

		return builder.Build();
	}
}

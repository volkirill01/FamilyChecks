using Microsoft.Extensions.Logging;
using FamilyChecks.Core;
using FamilyChecks.Services;
#if ANDROID
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.LifecycleEvents;
using Plugin.Firebase.Auth;
using Plugin.Firebase.Core.Platforms.Android;
#endif

namespace FamilyChecks;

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
		builder.Services.AddSingleton<ICloudSync, FirebaseCloudSync>();
#else
		builder.Services.AddSingleton<ICloudSync, LocalOnlyCloudSync>();
#endif
		builder.Services.AddSingleton(_ => new LocalDatabase(Path.Combine(FileSystem.AppDataDirectory, "familychecks.db3")));
		builder.Services.AddSingleton<SyncEngine>();
		builder.Services.AddSingleton<SyncRuntime>();
		builder.Services.AddSingleton<IconStorage>();

#if DEBUG
		builder.Logging.AddDebug();
#endif

		var app = builder.Build();
		AppServices.Provider = app.Services;
		Connectivity.Current.ConnectivityChanged += async (_, _) => await AppServices.Get<SyncRuntime>().RefreshSessionAsync();
		return app;
	}
}

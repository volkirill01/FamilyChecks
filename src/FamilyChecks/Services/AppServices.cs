using Microsoft.Extensions.DependencyInjection;

namespace FamilyChecks.Services;

internal static class AppServices
{
    public static IServiceProvider Provider { get; set; } = null!;
    public static T Get<T>() where T : notnull => Provider.GetRequiredService<T>();
}

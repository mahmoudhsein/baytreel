using BaytReel.Core.Common;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BaytReel.Core;

/// <summary>Registers the shared platform. Both hosts call this, then add the enabled product modules.</summary>
public static class CoreServiceCollectionExtensions
{
    public static IServiceCollection AddBaytReelCore(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<PhoneOptions>().BindConfiguration(PhoneOptions.SectionName);
        return services;
    }
}

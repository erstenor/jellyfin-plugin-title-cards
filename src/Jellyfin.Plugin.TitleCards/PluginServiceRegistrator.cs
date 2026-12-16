using Jellyfin.Plugin.TitleCards.Cards;
using Jellyfin.Plugin.TitleCards.Preferences;
using Jellyfin.Plugin.TitleCards.Variants;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.TitleCards;

/// <summary>
/// Registers the plugin's services with the server.
/// </summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<CandidateSource>();
        serviceCollection.AddSingleton<TitleCardService>();
        // One instance, both run as a hosted service and asked for by the API when choices change.
        serviceCollection.AddSingleton<ChangeMonitor>();
        serviceCollection.AddHostedService(provider => provider.GetRequiredService<ChangeMonitor>());
        serviceCollection.AddSingleton<VariantImageStore>();
        serviceCollection.AddSingleton<UserPreferenceStore>();
        serviceCollection.AddSingleton<Web.WebClientStatus>();
        serviceCollection.AddSingleton<VariantImageFilter>();
        serviceCollection.Configure<MvcOptions>(options => options.Filters.AddService<VariantImageFilter>());
    }
}

using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using PhoenicxTorBox.Filters;
using PhoenicxTorBox.Library;
using PhoenicxTorBox.Stats;
using PhoenicxTorBox.Tasks;
using PhoenicxTorBox.TorBox;

namespace PhoenicxTorBox;

/// <summary>Registers the plugin's services with Jellyfin.</summary>
public class ServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<TorBoxClient>();
        serviceCollection.AddSingleton<MediaProbe>();
        serviceCollection.AddSingleton<LibrarySync>();
        serviceCollection.AddSingleton<DirectPlayFilter>();
        serviceCollection.AddHostedService<SyncScheduleUpdater>();
        serviceCollection.AddHostedService<LibraryMover>();
        // Torvia Search (search any movie or show and add it to TorBox)
        serviceCollection.AddSingleton<TorviaSearch.Services.TmdbClient>();
        serviceCollection.AddSingleton<MissingImages>();
        serviceCollection.AddHostedService(sp => sp.GetRequiredService<MissingImages>());
        serviceCollection.AddSingleton<TorviaSearch.Services.TorrentioClient>();
        serviceCollection.AddSingleton<TorviaSearch.Services.TorBoxApi>();
        serviceCollection.AddSingleton<TorviaSearch.Services.AddStore>();
        serviceCollection.AddSingleton<TorviaSearch.Services.SearchService>();
        serviceCollection.AddHostedService<TorviaSearch.Services.DownloadResumer>();

        serviceCollection.AddSingleton<TitleGuard>();
        serviceCollection.AddHostedService(sp => sp.GetRequiredService<TitleGuard>());
        serviceCollection.AddSingleton<StreamStats>();
        serviceCollection.AddHostedService(sp => sp.GetRequiredService<StreamStats>());
        // Push notifications to PHOENIXA
        serviceCollection.AddSingleton<Push.PushStore>();
        serviceCollection.AddSingleton<Push.FcmSender>();
        serviceCollection.AddSingleton<Push.PushNotifier>();
        serviceCollection.AddHostedService(sp => sp.GetRequiredService<Push.PushNotifier>());
        // Live TV playlists for PHOENIXA. Its own HTTP client without request logging: the links are private.
        serviceCollection.AddSingleton<Live.LiveStore>();
        serviceCollection.AddHttpClient(Live.LiveStore.HttpClientName, c =>
            {
                c.Timeout = Timeout.InfiniteTimeSpan;
                c.DefaultRequestHeaders.UserAgent.ParseAdd("Torvia/2.0");
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                AutomaticDecompression = System.Net.DecompressionMethods.All,
            })
            .RemoveAllLoggers();
        serviceCollection.PostConfigure<MvcOptions>(o => o.Filters.AddService<DirectPlayFilter>());
    }
}

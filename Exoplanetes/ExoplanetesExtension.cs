using System.Runtime.InteropServices;
using Exoplanetes.Services;
using Microsoft.CommandPalette.Extensions;

namespace Exoplanetes;

[Guid("B9B5AD1C-350C-4D63-93FE-72A84933F7F9")]
public sealed partial class ExoplanetesExtension : IExtension, IDisposable
{
    private readonly ManualResetEvent _extensionDisposedEvent;
    private readonly ExoplanetesCommandsProvider _provider = new();

    public ExoplanetesExtension(ManualResetEvent extensionDisposedEvent)
    {
        _extensionDisposedEvent = extensionDisposedEvent;
    }

    public object? GetProvider(ProviderType providerType)
    {
        return providerType switch
        {
            ProviderType.Commands => _provider,
            _ => null,
        };
    }

    public void Dispose()
    {
        AchievementWatcherService.Shutdown();
        _provider.Dispose();
        _extensionDisposedEvent.Set();
    }
}

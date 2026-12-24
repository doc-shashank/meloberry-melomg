using Melomg.Domain.Configuration;
using Melomg.Domain.Kernel;

namespace Melomg.Application.Configuration;

public interface IDefaultSettingsRepository
{
    Task<MelomgDefaultsProfile> GetDefaultsAsync(CancellationToken cancellationToken = default);
    Task SaveDefaultsAsync(MelomgDefaultsProfile profile, CancellationToken cancellationToken = default);
    Task<MelomgDefaultsProfile> ResetDefaultsAsync(CancellationToken cancellationToken = default);
}

public interface IControlPanelServerHandle : IAsyncDisposable
{
    Uri BaseUrl { get; }
    Task Completion { get; }
}

public interface IControlPanelHost
{
    Uri ReserveEphemeralUri(int? preferredPort = null);
    Task<Result<IControlPanelServerHandle>> StartAsync(int? preferredPort = null, CancellationToken cancellationToken = default);
}

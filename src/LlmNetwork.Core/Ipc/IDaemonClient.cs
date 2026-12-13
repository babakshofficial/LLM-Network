namespace LlmNetwork;

/// <summary>A connection to the background service, as a tray app uses it.</summary>
internal interface IDaemonClient : IAsyncDisposable
{
    event Action<DaemonState>? StateChanged;
    event Action? Disconnected;

    Task<DaemonResponse> GetStateAsync();
    Task<DaemonResponse> SubscribeAsync();
    Task<DaemonResponse> CheckNowAsync();
    Task<DaemonResponse> SaveSettingsAsync(AppConfig config);
    Task<DaemonResponse> SetTimeZoneAsync(string id);
    Task<DaemonResponse> ShutdownAsync();
    Task<DaemonResponse> ResumeAsync();
}

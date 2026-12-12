/// <summary>Dahlia: a scripted update source for the auto-update schedule tests.</summary>
internal sealed class FakeDahliaUpdateSource : IDahliaUpdateSource
{
    public DahliaUpdateStatus Status { get; private set; }

    public DahliaUpdateInfo? Info { get; private set; }

    public event Action? StateChanged;

    public DahliaUpdateProgress? Progress { get; private set; }

    public event Action? ProgressChanged;

    public int CancelCalls { get; private set; }

    public int CheckCalls { get; private set; }

    public int DownloadCalls { get; private set; }

    public int InstallCalls { get; private set; }

    public FakeDahliaUpdateSource(DahliaUpdateStatus status = DahliaUpdateStatus.Idle)
    {
        Status = status;
    }

    public void Emit(DahliaUpdateStatus status, DahliaUpdateInfo? info = null)
    {
        Status = status;
        Info = info;
        StateChanged?.Invoke();
    }

    public Task CheckForUpdatesAsync()
    {
        CheckCalls++;
        return Task.CompletedTask;
    }

    public Task DownloadUpdateAsync()
    {
        DownloadCalls++;
        return Task.CompletedTask;
    }

    public Task CancelDownloadAsync()
    {
        CancelCalls++;
        // Like the real source: cancelling a running download settles back to Available.
        if (Status == DahliaUpdateStatus.Downloading)
        {
            Emit(DahliaUpdateStatus.Available, Info);
        }

        return Task.CompletedTask;
    }

    public void EmitProgress(DahliaUpdateProgress progress)
    {
        Progress = progress;
        ProgressChanged?.Invoke();
    }

    public Task QuitAndInstallAsync()
    {
        InstallCalls++;
        return Task.CompletedTask;
    }
}

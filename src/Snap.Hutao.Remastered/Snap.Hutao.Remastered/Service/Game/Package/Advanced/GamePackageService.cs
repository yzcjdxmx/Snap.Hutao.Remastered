// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using Snap.Hutao.Remastered.Core.DependencyInjection.Abstraction;
using Snap.Hutao.Remastered.Core.Diagnostics;
using Snap.Hutao.Remastered.Core.IO;
using Snap.Hutao.Remastered.Core.IO.Compression.Zstandard;
using Snap.Hutao.Remastered.Core.IO.Hashing;
using Snap.Hutao.Remastered.Core.Threading.RateLimiting;
using Snap.Hutao.Remastered.Factory.ContentDialog;
using Snap.Hutao.Remastered.Factory.IO;
using Snap.Hutao.Remastered.Factory.Progress;
using Snap.Hutao.Remastered.Service.Game.FileSystem;
using Snap.Hutao.Remastered.Service.Game.Configuration;
using Snap.Hutao.Remastered.Service.Game.Package.Advanced.Model;
using Snap.Hutao.Remastered.Service.Game.Package.Advanced.PackageOperation;
using Snap.Hutao.Remastered.Service.Notification;
using Snap.Hutao.Remastered.UI.Xaml.View.Dialog;
using Snap.Hutao.Remastered.UI.Xaml.View.Window;
using Snap.Hutao.Remastered.Web;
using Snap.Hutao.Remastered.Web.Hoyolab.Downloader;
using Snap.Hutao.Remastered.Web.Hoyolab.HoyoPlay.Connect.Branch;
using Snap.Hutao.Remastered.Web.Hoyolab.Takumi.Downloader.Proto;
using Snap.Hutao.Remastered.Web.Request.Builder;
using Snap.Hutao.Remastered.Web.Response;
using System.Collections.Immutable;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;

namespace Snap.Hutao.Remastered.Service.Game.Package.Advanced;

[Service(ServiceLifetime.Singleton, typeof(IGamePackageService))]
[SuppressMessage("", "CA1001")]
[SuppressMessage("", "SA1201")]
[SuppressMessage("", "SA1204")]
public sealed partial class GamePackageService : IGamePackageService
{
    public const string HttpClientName = "SophonChunkRateLimited";

    private readonly GamePackageServiceOperationInformationTraits informationTraits;
    private readonly IMemoryStreamFactory memoryStreamFactory;
    private readonly IHttpClientFactory httpClientFactory;
    private readonly IServiceProvider serviceProvider;
    private readonly IServerDomainService serverDomain;
    private readonly object operationStateLock = new();

    private CancellationTokenSource? operationCts;
    private TaskCompletionSource? operationTcs;
    private TaskCompletionSource? continueTcs;
    private AsyncManualResetEvent? operationResumeEvent;
    private IProgress<GamePackageOperationReport>? operationProgress;

    // The state of the running operation; every change goes through CommitStateLocked.
    private long operationIdSeed;
    private long operationId;
    private long stateVersion;
    private bool isUserPaused;
    private bool isGameProcessPaused;
    private long gamePauseGeneration;
    private string? failureReason;

    [GeneratedConstructor]
    public partial GamePackageService(IServiceProvider serviceProvider);

    public async ValueTask<bool> ExecuteOperationAsync(GamePackageOperationContext operationContext)
    {
        if (operationContext.InstallationAtPreparation is { } prepared)
        {
            IGameFileSystemView fs = operationContext.GameFileSystem;
            GameInstallationInfo current = GameInstallationReader.Read(fs.GameFilePath, fs.GameConfigurationFilePath, fs.ScriptVersionFilePath, fs.IsExecutableOversea);
            if (!prepared.MatchesVersionFiles(current))
            {
                serviceProvider.GetRequiredService<IMessenger>().Send(InfoBarMessage.Warning(SH.ViewModelGameInstallationChanged));
                return false;
            }
        }

        // Update and Verify write into the existing installation; a running game keeps its asset files open.
        if (operationContext.Kind is GamePackageOperationKind.Update or GamePackageOperationKind.Verify)
        {
            // A failed check starts the operation as before: no pause exists yet, and the writes report their own errors.
            if (await GetGameProcessStateAsync().ConfigureAwait(false) is GameProcessState.Running)
            {
                ITaskContext checkTaskContext = serviceProvider.GetRequiredService<ITaskContext>();

                // A leftover background process never exits by itself, so offer to end it here and go on.
                IContentDialogFactory contentDialogFactory = serviceProvider.GetRequiredService<IContentDialogFactory>();
                GameProcessRunningDialog dialog = await contentDialogFactory.CreateInstanceAsync<GameProcessRunningDialog>(serviceProvider).ConfigureAwait(false);
                if (await contentDialogFactory.EnqueueAndShowAsync(dialog).ShowTask.ConfigureAwait(false) is not Microsoft.UI.Xaml.Controls.ContentDialogResult.Primary)
                {
                    return false;
                }

                // Reports its own failure, such as access denied.
                if (!await GameLifeCycle.TryKillGameProcessAsync(checkTaskContext).ConfigureAwait(false))
                {
                    return false;
                }

                await checkTaskContext.SwitchToBackgroundAsync();
            }
        }

        await StopOperationAsync().ConfigureAwait(false);

        CancellationTokenSource operationCtsLocal = new();
        TaskCompletionSource operationTcsLocal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource continueTcsLocal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        AsyncManualResetEvent operationResumeEventLocal = new();
        operationResumeEventLocal.Set();

        lock (operationStateLock)
        {
            operationCts = operationCtsLocal;
            operationTcs = operationTcsLocal;
            continueTcs = continueTcsLocal;
            operationResumeEvent = operationResumeEventLocal;
        }

        ParallelOptions options = new()
        {
            CancellationToken = operationCtsLocal.Token,
            MaxDegreeOfParallelism = Environment.ProcessorCount,
        };

        using (IServiceScope scope = serviceProvider.CreateScope())
        {
            ITaskContext taskContext = scope.ServiceProvider.GetRequiredService<ITaskContext>();

            if (await informationTraits.EnsureAvailableFreeSpaceAndPrepareAsync(operationContext).ConfigureAwait(false) is not { } info)
            {
                return false;
            }

            await taskContext.SwitchToMainThreadAsync();

            // TODO: Move window creation out of this service.
            GamePackageOperationWindow window = scope.ServiceProvider.GetRequiredService<GamePackageOperationWindow>();
            IProgress<GamePackageOperationReport> progress = scope.ServiceProvider
                .GetRequiredService<IProgressFactory>()
                .CreateForMainThread<GamePackageOperationReport>(report =>
                {
                    if (XamlApplicationLifetime.Exiting) return;
                    window.HandleProgressUpdate(report);
                    operationContext.ProgressChanged?.Invoke(report);
                });

            await taskContext.SwitchToBackgroundAsync();

            long operationIdLocal;
            GamePackageOperationReport.StateChanged initialState;
            lock (operationStateLock)
            {
                operationIdLocal = ++operationIdSeed;
                operationId = operationIdLocal;
                operationProgress = progress;
                isUserPaused = false;
                isGameProcessPaused = false;
                failureReason = null;
                initialState = CommitStateLocked();
            }

            // The window learns the operation's identity from its first state.
            progress.Report(initialState);

            _ = window.CloseTask.ContinueWith(static (_, state) =>
            {
                (CancellationTokenSource cts, AsyncManualResetEvent resumeEvent) tuple = ((CancellationTokenSource cts, AsyncManualResetEvent resumeEvent))state!;
                tuple.resumeEvent.Set();
                try
                {
                    tuple.cts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }, (operationCtsLocal, operationResumeEventLocal), TaskScheduler.Default);

            bool result = false;
            using (HttpClient httpClient = httpClientFactory.CreateClient(HttpClientName))
            using (TokenBucketRateLimiter? limiter = StreamCopyRateLimiter.Create(serviceProvider))
            {
                IGamePackageOperation operation = scope.ServiceProvider.GetRequiredKeyedService<IGamePackageOperation>(operationContext.Kind);
                GamePackageServiceContext serviceContext = new(operationContext, info, progress, options, httpClient, limiter, operationResumeEventLocal);

                // The game can also be started, or found still running, after the operation has begun.
                using CancellationTokenSource gameWatchCts = CancellationTokenSource.CreateLinkedTokenSource(operationCtsLocal.Token);
                Task gameWatchTask = operationContext.Kind is GamePackageOperationKind.Update or GamePackageOperationKind.Verify
                    ? WatchGameProcessAsync(progress, operationIdLocal, gameWatchCts.Token)
                    : Task.CompletedTask;

                string FormatFailureMessage(Exception ex)
                {
                    StringBuilder messageBuilder = new();
                    if (!HttpRequestExceptionHandling.FormatException(messageBuilder, ex, null, serverDomain))
                    {
                        messageBuilder.AppendLine(ex.Message);
                    }

                    return messageBuilder.ToString().Trim();
                }

                // Shows the failure with Continue; true when the user continues, false when the window closes or the operation is cancelled.
                async ValueTask<bool> WaitForRetryAsync(string message)
                {
                    await taskContext.SwitchToBackgroundAsync();

                    // Continue also completes this signal when no failure waits on it; start each failure with a fresh one.
                    continueTcsLocal = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    GamePackageOperationReport.StateChanged failureState;
                    lock (operationStateLock)
                    {
                        continueTcs = continueTcsLocal;
                        failureReason = message.Trim();
                        failureState = CommitStateLocked();
                    }

                    progress.Report(failureState);

                    Task retryTask = continueTcsLocal.Task;
                    Task cancelTask = Task.Delay(Timeout.Infinite, operationCtsLocal.Token);
                    Task completedTask = await Task.WhenAny(retryTask, window.CloseTask, cancelTask).ConfigureAwait(false);
                    return completedTask == retryTask;
                }

                try
                {
                    while (true)
                    {
                        try
                        {
                            await operation.ExecuteAsync(serviceContext).ConfigureAwait(false);
                            result = true;
                            break;
                        }
                        catch (OperationCanceledException)
                        {
                            if (operationCtsLocal.IsCancellationRequested)
                            {
                                serviceProvider.GetRequiredService<IMessenger>().Send(InfoBarMessage.Warning(SH.ServicePackageAdvancedExecuteOperationCanceledTitle));
                                await window.CloseTask.ConfigureAwait(false);
                                return false;
                            }

                            throw;
                        }
                        catch (IOException ex) when (ex.IsSharingOrLockViolation())
                        {
                            // A file-in-use failure usually means the game (possibly a leftover background process) holds the asset files.
                            // The game check is async, so it cannot be part of the filter. It only enriches the message:
                            // a failed check keeps the original message and its retry.
                            string message = FormatFailureMessage(ex);
                            if (await GetGameProcessStateAsync().ConfigureAwait(false) is GameProcessState.Running)
                            {
                                message = SH.FormatServicePackageAdvancedGameIsRunningWithFailure(message);
                            }

                            if (!await WaitForRetryAsync(message).ConfigureAwait(false))
                            {
                                result = false;
                                break;
                            }
                        }
                        catch (Exception ex)
                        {
                            if (ex is HttpRequestException httpRequestException && HttpRequestExceptionHandling.HttpRequestExceptionToNetworkError(httpRequestException) is Web.NetworkError.NULL)
                            {
                                SentrySdk.CaptureException(ex);
                            }

                            if (!await WaitForRetryAsync(FormatFailureMessage(ex)).ConfigureAwait(false))
                            {
                                result = false;
                                break;
                            }
                        }
                    }
                }
                finally
                {
                    await gameWatchCts.CancelAsync().ConfigureAwait(false);
                    await gameWatchTask.ConfigureAwait(false);

                    operationTcsLocal.TrySetResult();
                    operationCtsLocal.Dispose();

                    lock (operationStateLock)
                    {
                        if (ReferenceEquals(operationCts, operationCtsLocal))
                        {
                            operationCts = null;
                        }

                        if (ReferenceEquals(operationTcs, operationTcsLocal))
                        {
                            operationTcs = null;
                        }

                        if (ReferenceEquals(continueTcs, continueTcsLocal))
                        {
                            continueTcs = null;
                        }

                        if (ReferenceEquals(operationResumeEvent, operationResumeEventLocal))
                        {
                            operationResumeEvent = null;
                        }

                        if (operationId == operationIdLocal)
                        {
                            operationId = 0;
                            operationProgress = null;
                            isUserPaused = false;
                            isGameProcessPaused = false;
                            failureReason = null;
                        }
                    }
                }
            }

            await window.CloseTask.ConfigureAwait(false);
            return result;
        }
    }

    public ValueTask CancelOperationAsync(GamePackageOperationState expected)
    {
        GamePackageOperationReport.StateChanged? report = null;
        IProgress<GamePackageOperationReport>? progress;
        lock (operationStateLock)
        {
            progress = operationProgress;

            // Only the operation the window shows; a second pause changes nothing.
            if (IsOperationLocked(expected) && !isUserPaused)
            {
                isUserPaused = true;
                report = CommitStateLocked();
            }
        }

        if (report is not null)
        {
            progress?.Report(report);
        }

        return ValueTask.CompletedTask;
    }

    public async ValueTask ContinueOperationAsync(GamePackageOperationState expected)
    {
        bool isGamePaused;
        lock (operationStateLock)
        {
            // Continue answers the state the user saw: any newer state, of this operation or another, is not that one.
            if (!IsCurrentLocked(expected))
            {
                return;
            }

            isGamePaused = isGameProcessPaused;
        }

        // A game pause ends only once the game is known to have exited: a failed check keeps it.
        bool canResume = !isGamePaused || await GetGameProcessStateAsync().ConfigureAwait(false) is GameProcessState.NotRunning;

        GamePackageOperationReport.StateChanged report;
        IProgress<GamePackageOperationReport>? progress;
        lock (operationStateLock)
        {
            // A change during the check, such as End process or a new game pause, is newer than this command.
            if (!IsCurrentLocked(expected))
            {
                return;
            }

            progress = operationProgress;
            if (canResume)
            {
                // Continue answers every reason the user saw: their own pause, the failure and the game pause checked above.
                isUserPaused = false;
                isGameProcessPaused = false;
                failureReason = null;
                continueTcs?.TrySetResult();
            }

            // When the game pause holds, the state is published again so the window asks once more.
            report = CommitStateLocked();
        }

        progress?.Report(report);
    }

    public async ValueTask ResumeAfterGameProcessEndedAsync(GamePackageOperationState expected)
    {
        lock (operationStateLock)
        {
            if (!IsSameGamePauseLocked(expected))
            {
                return;
            }
        }

        GameProcessState gameProcessState = await GetGameProcessStateAsync().ConfigureAwait(false);

        GamePackageOperationReport.StateChanged report;
        IProgress<GamePackageOperationReport>? progress;
        lock (operationStateLock)
        {
            // The pause may have ended during the check, or a later one begun: only the one the user answered ends here.
            if (!IsSameGamePauseLocked(expected))
            {
                return;
            }

            progress = operationProgress;
            if (gameProcessState is GameProcessState.NotRunning)
            {
                // Clears only the game pause: a pause by the user or a failure waiting for Continue stays.
                isGameProcessPaused = false;
            }

            // When the game still runs, or the check failed, the state is published again so the window asks once more.
            report = CommitStateLocked();
        }

        progress?.Report(report);
    }

    private bool IsOperationLocked(GamePackageOperationState expected)
    {
        return operationId is not 0 && expected.OperationId == operationId;
    }

    // Exactly the state the command was issued from: the version changes with every change of state.
    private bool IsCurrentLocked(GamePackageOperationState expected)
    {
        return IsOperationLocked(expected) && expected.Version == stateVersion;
    }

    // The same game pause the command answered: the generation tells it from a later pause of the same operation.
    private bool IsSameGamePauseLocked(GamePackageOperationState expected)
    {
        return IsOperationLocked(expected) && expected.IsGameProcessPaused && isGameProcessPaused && expected.GamePauseGeneration == gamePauseGeneration;
    }

    // Moves the gate and versions the snapshot. The caller reports it outside the lock; the window drops snapshots older than the one it shows.
    private GamePackageOperationReport.StateChanged CommitStateLocked()
    {
        stateVersion++;
        UpdateResumeEventLocked();
        return new(new(operationId, stateVersion, isUserPaused, isGameProcessPaused, gamePauseGeneration, failureReason));
    }

    // Writers run only while nothing holds the operation: neither the user nor a running game.
    private void UpdateResumeEventLocked()
    {
        if (isUserPaused || isGameProcessPaused)
        {
            operationResumeEvent?.Reset();
        }
        else
        {
            operationResumeEvent?.Set();
        }
    }

    private async ValueTask<GameProcessState> GetGameProcessStateAsync()
    {
        try
        {
            ITaskContext taskContext = serviceProvider.GetRequiredService<ITaskContext>();
            bool isGameRunning = await GameLifeCycle.IsGameRunningAsync(taskContext).ConfigureAwait(false);
            await taskContext.SwitchToBackgroundAsync();
            return isGameRunning ? GameProcessState.Running : GameProcessState.NotRunning;
        }
        catch (Exception ex)
        {
            SentrySdk.CaptureException(ex);
            return GameProcessState.Unknown;
        }
    }

    private async Task WatchGameProcessAsync(IProgress<GamePackageOperationReport> progress, long watchedOperationId, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            // One failed check must not stop the watching; only the operation ending does.
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);

                long version;
                lock (operationStateLock)
                {
                    // Already paused for the game: Continue or End process releases it once the game has exited.
                    if (isGameProcessPaused)
                    {
                        continue;
                    }

                    version = stateVersion;
                }

                GameProcessState gameProcessState = await GetGameProcessStateAsync().ConfigureAwait(false);

                // The operation may have ended during the check; a finished operation must not look paused.
                token.ThrowIfCancellationRequested();

                // A failed check is recorded; the next round checks again.
                if (gameProcessState is not GameProcessState.Running)
                {
                    continue;
                }

                GamePackageOperationReport.StateChanged? report = null;
                lock (operationStateLock)
                {
                    // Only this operation, and any change during the check, such as a resume, is newer than this result.
                    if (!token.IsCancellationRequested && operationId == watchedOperationId && version == stateVersion && !isGameProcessPaused)
                    {
                        // Hold the writers at their next WaitForExecutionAsync.
                        isGameProcessPaused = true;
                        gamePauseGeneration++;
                        report = CommitStateLocked();
                    }
                }

                // Reported outside the lock: the progress callback runs on the UI thread.
                if (report is not null)
                {
                    progress.Report(report);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // The operation finished, failed or was closed.
                break;
            }
            catch (Exception ex)
            {
                SentrySdk.CaptureException(ex);
            }
        }
    }

    private async ValueTask StopOperationAsync()
    {
        CancellationTokenSource? operationCtsLocal;
        TaskCompletionSource? operationTcsLocal;

        lock (operationStateLock)
        {
            operationCtsLocal = operationCts;
            operationTcsLocal = operationTcs;
            operationResumeEvent?.Set();
        }

        if (operationCtsLocal is null || operationTcsLocal is null)
        {
            return;
        }

        await operationCtsLocal.CancelAsync().ConfigureAwait(false);
        await operationTcsLocal.Task.ConfigureAwait(false);
    }

    public async ValueTask<SophonDecodedBuild?> DecodeManifestsAsync(IGameFileSystemView gameFileSystem, BranchWrapper? branch, CancellationToken token = default)
    {
        if (branch is null)
        {
            return default;
        }

        SophonBuild? build;
        using (IServiceScope scope = serviceProvider.CreateScope())
        {
            Response<SophonBuild> response = await scope.ServiceProvider
                .GetRequiredService<IOverseaSupportFactory<ISophonClient>>()
                .Create(gameFileSystem.IsExecutableOversea)
                .GetBuildAsync(branch, token)
                .ConfigureAwait(false);
            if (!ResponseValidator.TryValidate(response, scope.ServiceProvider, out build))
            {
                return default;
            }
        }

        return await DecodeManifestsAsync(gameFileSystem, build, token).ConfigureAwait(false);
    }

    public async ValueTask<SophonDecodedBuild?> DecodeManifestsAsync(IGameFileSystemView gameFileSystem, SophonBuild? build, CancellationToken token = default)
    {
        if (build is null)
        {
            return default;
        }

        using SentrySpanScope span = SentrySpanScope.StartOperation("game.decode_manifests", "game");
        span.SetData("game.manifest_count", build.Manifests.Count);

        long downloadTotalBytes = 0L;
        long totalBytes = 0L;
        ImmutableArray<SophonDecodedManifest>.Builder decodedManifests = ImmutableArray.CreateBuilder<SophonDecodedManifest>();
        using (HttpClient httpClient = httpClientFactory.CreateClient(HttpClientName))
        {
            foreach (SophonManifest sophonManifest in build.Manifests)
            {
                bool exclude = sophonManifest.MatchingField switch
                {
                    "game" => false,
                    "zh-cn" => !gameFileSystem.Audio.Chinese,
                    "en-us" => !gameFileSystem.Audio.English,
                    "ja-jp" => !gameFileSystem.Audio.Japanese,
                    "ko-kr" => !gameFileSystem.Audio.Korean,
                    _ => true,
                };

                if (exclude)
                {
                    continue;
                }

                downloadTotalBytes += sophonManifest.Stats.CompressedSize;
                totalBytes += sophonManifest.Stats.UncompressedSize;

                string manifestDownloadUrl = $"{sophonManifest.ManifestDownload.UrlPrefix}/{sophonManifest.Manifest.Id}?{sophonManifest.ManifestDownload.UrlSuffix}";
                try
                {
                    using (Stream rawManifestStream = await httpClient.GetStreamAsync(manifestDownloadUrl, token).ConfigureAwait(false))
                    {
                        using (ZstandardDecompressStream decompressor = new(rawManifestStream))
                        {
                            using (MemoryStream inMemoryManifestStream = await memoryStreamFactory.GetStreamAsync(decompressor).ConfigureAwait(false))
                            {
                                string manifestMd5 = await Hash.ToHexStringAsync(HashAlgorithmName.MD5, inMemoryManifestStream, token).ConfigureAwait(false);
                                if (manifestMd5.Equals(sophonManifest.Manifest.Checksum, StringComparison.OrdinalIgnoreCase))
                                {
                                    inMemoryManifestStream.Position = 0;
                                    decodedManifests.Add(new(sophonManifest.ChunkDownload.UrlPrefix, sophonManifest.ChunkDownload.UrlSuffix, SophonManifestProto.Parser.ParseFrom(inMemoryManifestStream)));
                                }
                            }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    return default;
                }
                catch (Exception ex)
                {
                    StringBuilder messageBuilder = new();
                    if (HttpRequestExceptionHandling.FormatException(messageBuilder, ex, manifestDownloadUrl, serverDomain))
                    {
                        serviceProvider.GetRequiredService<IMessenger>().Send(InfoBarMessage.Error(messageBuilder.ToString(), ex));
                    }
                    else
                    {
                        // IOException: The request was aborted.
                        // + IOException: Unable to read data from the transport connection: 远程主机强迫关闭了一个现有的连接。.
                        //   + SocketException | ConnectionReset: 远程主机强迫关闭了一个现有的连接。
                        SentrySdk.CaptureException(ex);
                    }

                    return default;
                }
            }
        }

        return new(build.Tag, downloadTotalBytes, totalBytes, decodedManifests.ToImmutable());
    }

    public async ValueTask<SophonDecodedPatchBuild?> DecodeDiffManifestsAsync(IGameFileSystemView gameFileSystem, BranchWrapper? branch, CancellationToken token = default)
    {
        if (branch is null)
        {
            return default;
        }

        if (!gameFileSystem.TryGetGameVersion(out string? version))
        {
            return default;
        }

        if (!branch.DiffTags.Contains(version))
        {
            return default;
        }

        SophonPatchBuild? build;
        using (IServiceScope scope = serviceProvider.CreateScope())
        {
            Response<SophonPatchBuild> response = await scope.ServiceProvider
                .GetRequiredService<IOverseaSupportFactory<ISophonClient>>()
                .Create(gameFileSystem.IsExecutableOversea)
                .GetPatchBuildAsync(branch, token)
                .ConfigureAwait(false);
            if (!ResponseValidator.TryValidate(response, scope.ServiceProvider, out build))
            {
                return default;
            }
        }

        return await DecodeDiffManifestsAsync(gameFileSystem, build, token).ConfigureAwait(false);
    }

    public async ValueTask<SophonDecodedPatchBuild?> DecodeDiffManifestsAsync(IGameFileSystemView gameFileSystem, SophonPatchBuild? patchBuild, CancellationToken token = default)
    {
        if (patchBuild is null)
        {
            return default;
        }

        if (!gameFileSystem.TryGetGameVersion(out string? version))
        {
            return default;
        }

        if (patchBuild.Manifests.Any(m => !m.Stats.ContainsKey(version)))
        {
            return default;
        }

        using SentrySpanScope span = SentrySpanScope.StartOperation("game.decode_diff_manifests", "game");
        span.SetData("game.manifest_count", patchBuild.Manifests.Count);

        long downloadTotalBytes = 0L;
        long downloadFileCount = 0L;
        long totalBytes = 0L;
        long installFileCount = 0L;
        ImmutableArray<SophonDecodedPatchManifest>.Builder decodedPatchManifests = ImmutableArray.CreateBuilder<SophonDecodedPatchManifest>();
        using (HttpClient httpClient = httpClientFactory.CreateClient(HttpClientName))
        {
            foreach (SophonPatchManifest sophonPatchManifest in patchBuild.Manifests)
            {
                bool exclude = sophonPatchManifest.MatchingField switch
                {
                    "game" => false,
                    "zh-cn" => !gameFileSystem.Audio.Chinese,
                    "en-us" => !gameFileSystem.Audio.English,
                    "ja-jp" => !gameFileSystem.Audio.Japanese,
                    "ko-kr" => !gameFileSystem.Audio.Korean,
                    _ => true,
                };

                if (exclude)
                {
                    continue;
                }

                ManifestStats stats = sophonPatchManifest.Stats[version];
                downloadTotalBytes += stats.CompressedSize;
                downloadFileCount += stats.ChunkCount;
                totalBytes += stats.UncompressedSize;
                installFileCount += stats.FileCount;

                string manifestDownloadUrl = $"{sophonPatchManifest.ManifestDownload.UrlPrefix}/{sophonPatchManifest.Manifest.Id}?{sophonPatchManifest.ManifestDownload.UrlSuffix}";
                try
                {
                    using (Stream rawManifestStream = await httpClient.GetStreamAsync(manifestDownloadUrl, token).ConfigureAwait(false))
                    {
                        using (ZstandardDecompressStream decompressor = new(rawManifestStream))
                        {
                            using (MemoryStream inMemoryManifestStream = await memoryStreamFactory.GetStreamAsync(decompressor).ConfigureAwait(false))
                            {
                                string manifestMd5 = await Hash.ToHexStringAsync(HashAlgorithmName.MD5, inMemoryManifestStream, token).ConfigureAwait(false);
                                if (manifestMd5.Equals(sophonPatchManifest.Manifest.Checksum, StringComparison.OrdinalIgnoreCase))
                                {
                                    inMemoryManifestStream.Position = 0;
                                    decodedPatchManifests.Add(new(version, patchBuild.Tag, sophonPatchManifest.DiffDownload.UrlPrefix, sophonPatchManifest.DiffDownload.UrlSuffix, PatchManifest.Parser.ParseFrom(inMemoryManifestStream)));
                                }
                            }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    return default;
                }
            }
        }

        return new(version, patchBuild.Tag, downloadTotalBytes, downloadFileCount, totalBytes, installFileCount, decodedPatchManifests.ToImmutable());
    }
}

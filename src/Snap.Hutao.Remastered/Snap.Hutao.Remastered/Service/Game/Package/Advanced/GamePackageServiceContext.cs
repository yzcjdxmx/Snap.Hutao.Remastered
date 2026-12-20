// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using Snap.Hutao.Remastered.Service.Game.Package.Advanced.AssetOperation;
using System.Buffers;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Threading.RateLimiting;

namespace Snap.Hutao.Remastered.Service.Game.Package.Advanced;

public readonly struct GamePackageServiceContext
{
    public readonly GamePackageOperationContext Operation;
    public readonly GamePackageOperationInfo Information;
    public readonly IProgress<GamePackageOperationReport> Progress;
    public readonly ParallelOptions ParallelOptions;
    public readonly ConcurrentDictionary<string, Void> DuplicatedChunkNames = [];
    public readonly HttpClient HttpClient;
    public readonly TokenBucketRateLimiter? StreamCopyRateLimiter;
    public readonly ConcurrentDictionary<string, Void> DownloadedPatches = [];

    private readonly AsyncKeyedLock<string> chunkLocks = new();
    private readonly AsyncManualResetEvent operationResumeEvent;

    public GamePackageServiceContext(GamePackageOperationContext operation, GamePackageOperationInfo information, IProgress<GamePackageOperationReport> progress, ParallelOptions parallelOptions, HttpClient httpClient, TokenBucketRateLimiter? rateLimiter, AsyncManualResetEvent operationResumeEvent)
    {
        Operation = operation;
        Information = information;
        Progress = progress;
        ParallelOptions = parallelOptions;
        HttpClient = httpClient;
        StreamCopyRateLimiter = rateLimiter;
        this.operationResumeEvent = operationResumeEvent;
    }

    public CancellationToken CancellationToken { get => ParallelOptions.CancellationToken; }

    public ValueTask WaitForExecutionAsync()
    {
        return WaitForExecutionAsync(CancellationToken);
    }

    /// <summary>Waits while the operation is paused.</summary>
    /// <param name="token">The caller's token, such as the one a parallel loop passes to its body. It must be the operation's token or linked to it, as loop tokens are.</param>
    public async ValueTask WaitForExecutionAsync(CancellationToken token)
    {
        // A loop cancels its own token when another body fails: a paused body must stop waiting then, too.
        token.ThrowIfCancellationRequested();
        await operationResumeEvent.WaitAsync().WaitAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
    }

    /// <summary>Options for a loop nested in another loop's body: it stops with the outer loop, not only with the operation.</summary>
    public ParallelOptions CreateNestedParallelOptions(CancellationToken token)
    {
        return new()
        {
            CancellationToken = token,
            MaxDegreeOfParallelism = ParallelOptions.MaxDegreeOfParallelism,
        };
    }

    /// <summary>Copies a finished asset to its file, waiting at each buffer while the operation is paused.</summary>
    public async ValueTask CopyToAssetFileAsync(Stream source, Stream destination, CancellationToken token)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(GameAssetOperation.ChunkBufferSize);
        try
        {
            while (true)
            {
                await WaitForExecutionAsync(token).ConfigureAwait(false);
                int bytesRead = await source.ReadAsync(buffer, token).ConfigureAwait(false);
                if (bytesRead <= 0)
                {
                    break;
                }

                await destination.WriteAsync(buffer.AsMemory(0, bytesRead), token).ConfigureAwait(false);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public string EnsureAssetTargetDirectoryExists(string assetName)
    {
        if (Operation.Kind is GamePackageOperationKind.ExtractBlocks or GamePackageOperationKind.ExtractExecutable)
        {
            assetName = Path.GetFileName(assetName);
        }

        string targetPath = Path.Combine(Operation.EffectiveGameDirectory, assetName);

        string? directory = Path.GetDirectoryName(targetPath);
        ArgumentNullException.ThrowIfNull(directory);
        Directory.CreateDirectory(directory);

        return targetPath;
    }

    [SuppressMessage("", "SH003")]
    public Task<AsyncKeyedLock<string>.Releaser> ExclusiveProcessChunkAsync(string chunkName, CancellationToken token)
    {
        return chunkLocks.LockAsync(chunkName);
    }
}
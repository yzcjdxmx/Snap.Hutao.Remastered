// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using Microsoft.Win32.SafeHandles;
using Snap.Hutao.Remastered.Core.DependencyInjection.Abstraction;
using Snap.Hutao.Remastered.Core.IO;
using Snap.Hutao.Remastered.Core.IO.Compression.Zstandard;
using Snap.Hutao.Remastered.Core.IO.Hashing;
using Snap.Hutao.Remastered.Factory.IO;
using Snap.Hutao.Remastered.Service.Game.FileSystem;
using Snap.Hutao.Remastered.Service.Game.Package.Advanced.AssetOperation;
using Snap.Hutao.Remastered.Service.Game.Package.Advanced.Model;
using Snap.Hutao.Remastered.Service.Game.Scheme;
using Snap.Hutao.Remastered.Web.Hoyolab.Downloader;
using Snap.Hutao.Remastered.Web.Hoyolab.HoyoPlay.Connect.Branch;
using Snap.Hutao.Remastered.Web.Hoyolab.HoyoPlay.Connect.DeprecatedFile;
using Snap.Hutao.Remastered.Web.Hoyolab.Takumi.Downloader.Proto;
using Snap.Hutao.Remastered.Web.Response;
using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace Snap.Hutao.Remastered.Service.Game.Package;

[Service(ServiceLifetime.Transient, typeof(IPackageConverter))]
public sealed partial class PackageConverter : IPackageConverter
{
    private readonly IMemoryStreamFactory memoryStreamFactory;
    private readonly ILogger<PackageConverter> logger;
    private readonly IServiceProvider serviceProvider;

    [GeneratedConstructor]
    public partial PackageConverter(IServiceProvider serviceProvider);

    public async ValueTask EnsureDeprecatedFilesAndSDKAsync(PackageConverterDeprecationContext context)
    {
        ConversionTransaction transaction = context.Transaction;
        string gameDirectory = context.GameFileSystem.GameDirectory;
        string? extracted = null;
        if (context.GameChannelSdk is not null)
        {
            var package = context.GameChannelSdk.ChannelSdkPackage;
            string stage = transaction.NewStage();
            string archive = Path.Combine(stage, "channel.zip");
            extracted = Path.Combine(stage, "extracted");
            using (Stream web = await context.HttpClient.GetStreamAsync(package.Url).ConfigureAwait(false))
            using (FileStream output = File.Create(archive))
            {
                await web.CopyToAsync(output).ConfigureAwait(false);
            }

            await VerifyFileAsync(archive, package.Size, package.MD5).ConfigureAwait(false);
            await ZipFile.ExtractToDirectoryAsync(archive, extracted, false).ConfigureAwait(false);
        }

        transaction.Remove(Path.Combine(gameDirectory, GameConstants.YuanShenData, "Plugins\\PCGameSDK.dll"));
        transaction.Remove(Path.Combine(gameDirectory, GameConstants.GenshinImpactData, "Plugins\\PCGameSDK.dll"));
        transaction.Remove(Path.Combine(gameDirectory, GameConstants.YuanShenData, "Plugins\\EOSSDK-Win64-Shipping.dll"));
        transaction.Remove(Path.Combine(gameDirectory, GameConstants.GenshinImpactData, "Plugins\\EOSSDK-Win64-Shipping.dll"));
        transaction.Remove(Path.Combine(gameDirectory, GameConstants.YuanShenData, "Plugins\\PluginEOSSDK.dll"));
        transaction.Remove(Path.Combine(gameDirectory, GameConstants.GenshinImpactData, "Plugins\\PluginEOSSDK.dll"));
        transaction.Remove(Path.Combine(gameDirectory, "sdk_pkg_version"));

        if (extracted is not null)
        {
            foreach (string item in Directory.GetFiles(extracted, "*", SearchOption.AllDirectories))
            {
                transaction.Move(item, ConversionTransaction.Under(gameDirectory, Path.GetRelativePath(extracted, item)));
            }
        }

        if (context.DeprecatedFiles is not null)
        {
            foreach (DeprecatedFile file in context.DeprecatedFiles.DeprecatedFiles)
            {
                string filePath = ConversionTransaction.Under(gameDirectory, file.Name);
                transaction.Move(filePath, $"{filePath}.backup", optional: true);
            }
        }
    }

    private static async ValueTask VerifyFileAsync(string path, long size, string digest)
    {
        if (new System.IO.FileInfo(path).Length != size ||
            !string.Equals(await Hash.FileToHexStringAsync(HashAlgorithmName.MD5, path).ConfigureAwait(false), digest, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"转换文件校验失败 {Path.GetFileName(path)}");
        }
    }

    public async ValueTask<bool> EnsureGameResourceAsync(PackageConverterContext context)
    {
        // 基本步骤与 ScatteredPackageConverter 相同
        // 以 国服 -> 国际服 为例
        // 1. 获取两服的清单文件
        //
        // 2. 对比两者差异，（类似更新处理）
        //    国际服有 & 国服没有的 为新增
        //    国际服有 & 国服也有的 为替换或修补
        //    剩余国际服没有 & 国服有的 为备份
        //    生成对应的操作信息项，对比文件的尺寸与MD5
        //
        // 3. 根据操作信息项，提取其中需要下载的项进行缓存对比或下载
        //    若缓存中文件的尺寸与MD5与操作信息项中的一致则直接跳过
        //    每个文件下载后需要验证文件文件的尺寸与MD5
        //    若出现下载失败的情况，终止转换进程，此时国服文件尚未替换
        //
        // 4. 全部资源下载完成后，根据操作信息项，进行文件替换
        //    处理顺序：备份/替换/新增
        //    替换操作等于 先备份国服文件，随后新增国际服文件
        // TODO: 可能会存在大量相似代码，逻辑完成后再进行重构
        ArgumentNullException.ThrowIfNull(context.CurrentBranch);
        ArgumentNullException.ThrowIfNull(context.TargetBranch);

        // Step 1
        context.Progress.Report(new(SH.UIXamlViewSpecializedSophonProgressDefault));
        SophonDecodedBuild? currentBuild = await DecodeManifestsAsync(context, context.CurrentBranch, context.CurrentScheme).ConfigureAwait(false);
        SophonDecodedBuild? targetBuild = await DecodeManifestsAsync(context, context.TargetBranch, context.TargetScheme).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(currentBuild);
        ArgumentNullException.ThrowIfNull(targetBuild);

        // Step 2
        List<PackageItemOperationForSophonChunks> diffOperations = GetDiffOperations(currentBuild, targetBuild).ToList();
        diffOperations.SortBy(o => o.Kind);
        InitializeDuplicatedChunkNames(context, diffOperations.SelectMany(a => a.DiffChunks.Select(c => c.AssetChunk)));

        // Step 3
        await PrepareCacheFilesAsync(context, diffOperations).ConfigureAwait(false);

        // Step 4
        return ReplaceGameResource(context, diffOperations);
    }

    private static IEnumerable<PackageItemOperationForSophonChunks> GetDiffOperations(SophonDecodedBuild currentDecodedBuild, SophonDecodedBuild targetDecodedBuild)
    {
        foreach ((SophonDecodedManifest currentManifest, SophonDecodedManifest targetManifest) in currentDecodedBuild.Manifests.Zip(targetDecodedBuild.Manifests))
        {
            foreach (AssetProperty targetAsset in targetManifest.Data.Assets)
            {
                if (currentManifest.Data.Assets.FirstOrDefault(currentAsset => IsSameAsset(currentAsset, targetAsset)) is not { } currentAsset)
                {
                    yield return PackageItemOperationForSophonChunks.Add(targetManifest.UrlPrefix, targetManifest.UrlSuffix, targetAsset);
                    continue;
                }

                if (currentAsset.AssetHashMd5.Equals(targetAsset.AssetHashMd5, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                List<SophonChunk> diffChunks = [];
                foreach (AssetChunk chunk in targetAsset.AssetChunks)
                {
                    if (currentAsset.AssetChunks.FirstOrDefault(c => c.ChunkDecompressedHashMd5.Equals(chunk.ChunkDecompressedHashMd5, StringComparison.OrdinalIgnoreCase)) is null)
                    {
                        diffChunks.Add(new(targetManifest.UrlPrefix, targetManifest.UrlSuffix, chunk));
                    }
                }

                yield return PackageItemOperationForSophonChunks.ModifyOrReplace(targetManifest.UrlPrefix, targetManifest.UrlSuffix, currentAsset, targetAsset, diffChunks);
            }

            foreach (AssetProperty currentAsset in currentManifest.Data.Assets)
            {
                if (targetManifest.Data.Assets.FirstOrDefault(a => IsSameAsset(a, currentAsset)) is null)
                {
                    yield return PackageItemOperationForSophonChunks.Backup(currentAsset);
                }
            }
        }

        static bool IsSameAsset(AssetProperty currentAsset, AssetProperty targetAsset)
        {
            // Ignore YuanShen_Data/ or GenshinImpact_Data/
            string currentAssetName = currentAsset.AssetName[(currentAsset.AssetName.IndexOf('/', StringComparison.OrdinalIgnoreCase) + 1)..];
            string targetAssetName = targetAsset.AssetName[(targetAsset.AssetName.IndexOf('/', StringComparison.OrdinalIgnoreCase) + 1)..];
            return currentAssetName.Equals(targetAssetName, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static void InitializeDuplicatedChunkNames(PackageConverterContext context, IEnumerable<AssetChunk> chunks)
    {
        Debug.Assert(context.DuplicatedChunkNames.IsEmpty);
        IEnumerable<string> names = chunks
            .GroupBy(chunk => chunk.ChunkName)
            .Where(group => group.Skip(1).Any())
            .Select(group => group.Key)
            .Distinct();

        foreach (string name in names)
        {
            context.DuplicatedChunkNames.TryAdd(name, default);
        }
    }

    private static async ValueTask DownloadChunksAsync(PackageConverterContext context, IEnumerable<SophonChunk> sophonChunks)
    {
        await Parallel.ForEachAsync(sophonChunks, context.ParallelOptions, (chunk, token) => DownloadChunkAsync(context, chunk)).ConfigureAwait(false);
    }

    private static async ValueTask DownloadChunkAsync(PackageConverterContext context, SophonChunk sophonChunk)
    {
        Directory.CreateDirectory(context.ServerCacheChunksFolder);
        string chunkPath = ConversionTransaction.Under(context.ServerCacheChunksFolder, sophonChunk.AssetChunk.ChunkName);

        using (await context.ExclusiveProcessChunkAsync(sophonChunk.AssetChunk.ChunkName).ConfigureAwait(false))
        {
            if (File.Exists(chunkPath))
            {
                string chunkXxh64 = await XxHash64.HashFileAsync(chunkPath).ConfigureAwait(false);
                if (chunkXxh64.Equals(sophonChunk.AssetChunk.ChunkName.Split("_")[0], StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                File.Delete(chunkPath);
            }

            using (FileStream fileStream = File.Create(chunkPath))
            {
                fileStream.Position = 0;

                using (Stream webStream = await context.HttpClient.GetStreamAsync(sophonChunk.ChunkDownloadUrl).ConfigureAwait(false))
                {
                    using (StreamCopyWorker<PackageConvertStatus> worker = new(webStream, fileStream, (_, totalBytesRead) => new PackageConvertStatus(sophonChunk.AssetChunk.ChunkName, totalBytesRead, sophonChunk.AssetChunk.ChunkSize)))
                    {
                        await worker.CopyAsync(context.Progress).ConfigureAwait(false);

                        fileStream.Position = 0;
                        string chunkXxh64 = await XxHash64.HashAsync(fileStream).ConfigureAwait(false);
                        if (chunkXxh64.Equals(sophonChunk.AssetChunk.ChunkName.Split("_")[0], StringComparison.OrdinalIgnoreCase))
                        {
                            return;
                        }
                    }
                }
            }
        }
    }

    private static async ValueTask MergeNewAssetAsync(PackageConverterContext context, AssetProperty assetProperty)
    {
        using (SafeFileHandle fileHandle = File.OpenHandle(context.GetServerCacheTargetFilePath(assetProperty.AssetName), FileMode.Create, FileAccess.Write, FileShare.None, preallocationSize: assetProperty.AssetSize))
        {
            await Parallel.ForEachAsync(assetProperty.AssetChunks, context.ParallelOptions, (chunk, token) => MergeChunkIntoAssetAsync(context, fileHandle, chunk)).ConfigureAwait(false);
        }
    }

    private static async ValueTask MergeChunkIntoAssetAsync(PackageConverterContext context, SafeFileHandle fileHandle, AssetChunk chunk)
    {
        using (IMemoryOwner<byte> memoryOwner = MemoryPool<byte>.Shared.Rent(GameAssetOperation.ChunkBufferSize))
        {
            Memory<byte> buffer = memoryOwner.Memory;

            string chunkPath = ConversionTransaction.Under(context.ServerCacheChunksFolder, chunk.ChunkName);
            if (!File.Exists(chunkPath))
            {
                throw new FileNotFoundException("转换所需文件丢失", chunkPath);
            }

            using (await context.ExclusiveProcessChunkAsync(chunk.ChunkName).ConfigureAwait(true))
            {
                using (FileStream chunkFile = File.OpenRead(chunkPath))
                {
                    using (ZstandardDecompressStream decompressStream = new(chunkFile))
                    {
                        long offset = chunk.ChunkOnFileOffset;
                        do
                        {
                            int bytesRead = await decompressStream.ReadAsync(buffer).ConfigureAwait(true);
                            if (bytesRead <= 0)
                            {
                                break;
                            }

                            await RandomAccess.WriteAsync(fileHandle, buffer[..bytesRead], offset).ConfigureAwait(true);
                            offset += bytesRead;
                        }
                        while (true);
                    }
                }

                if (!context.DuplicatedChunkNames.ContainsKey(chunk.ChunkName))
                {
                    FileOperation.Delete(chunkPath);
                }
            }
        }
    }

    private async ValueTask<SophonDecodedBuild?> DecodeManifestsAsync(PackageConverterContext context, BranchWrapper branch, LaunchScheme scheme)
    {
        SophonBuild? build;
        using (IServiceScope scope = serviceProvider.CreateScope())
        {
            ISophonClient client = scope.ServiceProvider
                .GetRequiredService<IOverseaSupportFactory<ISophonClient>>()
                .Create(scheme.IsOversea);

            Response<SophonBuild> response = await client.GetBuildAsync(branch).ConfigureAwait(false);
            if (!ResponseValidator.TryValidate(response, serviceProvider, out build))
            {
                return default;
            }
        }

        SophonManifest sophonManifest = build.Manifests.Single(m => m.MatchingField == "game");
        if (!context.GameFileSystem.TryGetGameVersion(out string? localVersion))
        {
            throw new InvalidDataException("无法确认本地游戏版本，已停止转换。请先校验游戏版本。");
        }

        ConversionManifestCache.RequireSameVersion(localVersion, branch.Tag, build.Tag);
        string identity = $"{scheme.GameId}|{localVersion}|{branch.Branch}|{branch.PackageId}|{branch.Tag}|{build.BuildId}|{sophonManifest.Manifest.Id}";
        string manifestDownloadUrl = $"{sophonManifest.ManifestDownload.UrlPrefix}/{sophonManifest.Manifest.Id}";
        SophonManifestProto data = await ConversionManifestCache.ReadAsync(context.ServerCacheFolder, scheme.IsOversea,
            identity, sophonManifest.Manifest.Checksum, DownloadAsync, static bytes => SophonManifestProto.Parser.ParseFrom(bytes)).ConfigureAwait(false);
        SophonDecodedManifest decodedManifest = new(sophonManifest.ChunkDownload.UrlPrefix, sophonManifest.ChunkDownload.UrlSuffix, data);
        return new(build.Tag, sophonManifest.Stats.CompressedSize, sophonManifest.Stats.UncompressedSize, [decodedManifest]);

        async Task<byte[]> DownloadAsync()
        {
            using Stream raw = await context.HttpClient.GetStreamAsync(manifestDownloadUrl).ConfigureAwait(false);
            using ZstandardDecompressStream decompressor = new(raw);
            using MemoryStream decoded = await memoryStreamFactory.GetStreamAsync(decompressor).ConfigureAwait(false);
            return decoded.ToArray();
        }
    }

    private async ValueTask PrepareCacheFilesAsync(PackageConverterContext context, List<PackageItemOperationForSophonChunks> operations)
    {
        foreach (PackageItemOperationForSophonChunks operation in operations)
        {
            ValueTask task = operation.Kind switch
            {
                PackageItemOperationKind.Replace or PackageItemOperationKind.Add => SkipOrProcessAsync(context, operation),
                _ => ValueTask.CompletedTask,
            };

            await task.ConfigureAwait(false);
        }

        if (Directory.Exists(context.ServerCacheChunksFolder))
        {
            Directory.Delete(context.ServerCacheChunksFolder, true);
        }
    }

    private async ValueTask SkipOrProcessAsync(PackageConverterContext context, PackageItemOperationForSophonChunks operation)
    {
        string cacheFile = context.GetServerCacheTargetFilePath(operation.NewAsset.AssetName);

        if (File.Exists(cacheFile))
        {
            if (operation.NewAsset.AssetSize == new System.IO.FileInfo(cacheFile).Length)
            {
                if (operation.NewAsset.AssetHashMd5.Equals(await Hash.FileToHexStringAsync(HashAlgorithmName.MD5, cacheFile).ConfigureAwait(false), StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            // Invalid file, delete it
            File.Delete(cacheFile);
        }

        string? directory = Path.GetDirectoryName(cacheFile);
        ArgumentException.ThrowIfNullOrEmpty(directory);
        Directory.CreateDirectory(directory);

        await EnsureAssetAsync(context, operation).ConfigureAwait(false);
        await VerifyFileAsync(cacheFile, operation.NewAsset.AssetSize, operation.NewAsset.AssetHashMd5).ConfigureAwait(false);
    }

    private async ValueTask EnsureAssetAsync(PackageConverterContext context, PackageItemOperationForSophonChunks asset)
    {
        if (asset.Kind == PackageItemOperationKind.Replace && !File.Exists(context.GetGameFolderFilePath(asset.OldAsset.AssetName)))
        {
            // No original asset to patch. Fetch the full target before touching the live installation.
            await DownloadChunksAsync(context, asset.NewAsset.AssetChunks.Select(chunk => new SophonChunk(asset.UrlPrefix, asset.UrlSuffix, chunk))).ConfigureAwait(false);
            await MergeNewAssetAsync(context, asset.NewAsset).ConfigureAwait(false);
            return;
        }

        IEnumerable<SophonChunk> chunks = asset.Kind switch
        {
            PackageItemOperationKind.Add => asset.NewAsset.AssetChunks.Select(chunk => new SophonChunk(asset.UrlPrefix, asset.UrlSuffix, chunk)),
            PackageItemOperationKind.Replace => asset.DiffChunks,
            _ => [],
        };

        await DownloadChunksAsync(context, chunks).ConfigureAwait(false);
        await MergeAssetAsync(context, asset).ConfigureAwait(false);
    }

    private async ValueTask MergeAssetAsync(PackageConverterContext context, PackageItemOperationForSophonChunks asset)
    {
        ValueTask task = asset.Kind switch
        {
            PackageItemOperationKind.Add => MergeNewAssetAsync(context, asset.NewAsset),
            PackageItemOperationKind.Replace => MergeDiffAssetAsync(context, asset),
            _ => ValueTask.CompletedTask,
        };

        // TODO: Set Progress as indeterminate
        await task.ConfigureAwait(false);
    }

    private async ValueTask MergeDiffAssetAsync(PackageConverterContext context, PackageItemOperationForSophonChunks asset)
    {
        using (MemoryStream newAssetStream = memoryStreamFactory.GetStream())
        {
            string oldAssetPath = context.GetGameFolderFilePath(asset.OldAsset.AssetName);
            if (!File.Exists(oldAssetPath))
            {
                throw new FileNotFoundException("转换所需文件丢失", oldAssetPath);
            }

            using (SafeFileHandle oldAssetHandle = File.OpenHandle(oldAssetPath, options: FileOptions.RandomAccess))
            {
                foreach (AssetChunk chunk in asset.NewAsset.AssetChunks)
                {
                    newAssetStream.Position = chunk.ChunkOnFileOffset;

                    if (asset.OldAsset.AssetChunks.FirstOrDefault(c => c.ChunkDecompressedHashMd5 == chunk.ChunkDecompressedHashMd5) is not { } oldChunk)
                    {
                        string chunkPath = ConversionTransaction.Under(context.ServerCacheChunksFolder, chunk.ChunkName);
                        if (!File.Exists(chunkPath))
                        {
                            throw new FileNotFoundException("转换所需文件丢失", chunkPath);
                        }

                        using (await context.ExclusiveProcessChunkAsync(chunk.ChunkName).ConfigureAwait(false))
                        {
                            using (FileStream diffStream = File.OpenRead(chunkPath))
                            {
                                using (ZstandardDecompressStream decompressor = new(diffStream))
                                {
                                    await decompressor.CopyToAsync(newAssetStream).ConfigureAwait(false);
                                }
                            }

                            if (!context.DuplicatedChunkNames.ContainsKey(chunk.ChunkName))
                            {
                                FileOperation.Delete(chunkPath);
                            }
                        }
                    }
                    else
                    {
                        using (IMemoryOwner<byte> memoryOwner = MemoryPool<byte>.Shared.Rent(GameAssetOperation.ChunkBufferSize))
                        {
                            Memory<byte> buffer = memoryOwner.Memory;
                            long offset = oldChunk.ChunkOnFileOffset;
                            long bytesToCopy = oldChunk.ChunkSizeDecompressed;
                            while (bytesToCopy > 0)
                            {
                                int bytesRead = await RandomAccess.ReadAsync(oldAssetHandle, buffer[..(int)Math.Min(buffer.Length, bytesToCopy)], offset).ConfigureAwait(false);
                                if (bytesRead <= 0)
                                {
                                    break;
                                }

                                await newAssetStream.WriteAsync(buffer[..bytesRead]).ConfigureAwait(false);
                                offset += bytesRead;
                                bytesToCopy -= bytesRead;
                            }
                        }
                    }
                }
            }

            string path = context.GetServerCacheTargetFilePath(asset.NewAsset.AssetName);
            using (FileStream newAssetFileStream = File.Create(path))
            {
                newAssetStream.Position = 0;
                await newAssetStream.CopyToAsync(newAssetFileStream).ConfigureAwait(false);
            }
        }
    }

    private bool ReplaceGameResource(PackageConverterContext context, List<PackageItemOperationForSophonChunks> operations)
    {
        ConversionTransaction transaction = context.Transaction;
        foreach (PackageItemOperationForSophonChunks operation in operations)
        {
            if (operation.Kind is PackageItemOperationKind.Backup or PackageItemOperationKind.Replace)
            {
                string name = operation.OldAsset.AssetName;
                context.Progress.Report(new(SH.FormatServiceGamePackageConvertMoveFileBackup(name)));
                string original = context.GetGameFolderFilePath(name);
                string backup = context.GetServerCacheBackupFilePath(name);
                logger.LogInformation("Backing file from:{Src} to:{Dst}", original, backup);
                transaction.Move(original, backup, optional: true);
            }
        }

        // Rename before placing new assets. Do not create a second _Data tree just to merge it.
        context.Progress.Report(new(SH.FormatServiceGamePackageConvertMoveFileRename(context.FromDataFolderName, context.ToDataFolderName)));
        transaction.MoveDirectory(context.FromDataFolder, context.ToDataFolder);
        foreach (PackageItemOperationForSophonChunks operation in operations)
        {
            if (operation.Kind is PackageItemOperationKind.Add or PackageItemOperationKind.Replace)
            {
                string name = operation.NewAsset.AssetName;
                context.Progress.Report(new(SH.FormatServiceGamePackageConvertMoveFileRestore(name)));
                string cached = context.GetServerCacheTargetFilePath(name);
                string target = context.GetGameFolderFilePath(name);
                logger.LogInformation("Restoring file from:{Src} to:{Dst}", cached, target);
                transaction.Move(cached, target);
            }
        }

        return true;
    }
}

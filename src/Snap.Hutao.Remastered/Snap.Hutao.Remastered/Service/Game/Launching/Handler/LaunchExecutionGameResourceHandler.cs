// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using Microsoft.Win32.SafeHandles;
using Snap.Hutao.Remastered.Core.Diagnostics;
using Snap.Hutao.Remastered.Core.ExceptionService;
using Snap.Hutao.Remastered.Core.Setting;
using Snap.Hutao.Remastered.Factory.ContentDialog;
using Snap.Hutao.Remastered.Model.Intrinsic;
using Snap.Hutao.Remastered.Service.Game.Configuration;
using Snap.Hutao.Remastered.Service.Game.FileSystem;
using Snap.Hutao.Remastered.Service.Game.Launching.Context;
using Snap.Hutao.Remastered.Service.Game.Package;
using Snap.Hutao.Remastered.Service.Game.Package.Advanced;
using Snap.Hutao.Remastered.Service.Notification;
using System.IO;
using System.Net.Http;

namespace Snap.Hutao.Remastered.Service.Game.Launching.Handler;

public sealed class LaunchExecutionGameResourceHandler : AbstractLaunchExecutionHandler
{
    private readonly bool convertOnly;

    public LaunchExecutionGameResourceHandler(bool convertOnly)
    {
        this.convertOnly = convertOnly;
    }

    public override async ValueTask BeforeAsync(BeforeLaunchExecutionContext context)
    {
        if (!ShouldConvert(context))
        {
            context.ServiceProvider.GetRequiredService<IGameConfigurationFileService>()
                .Backup(context.FileSystem.GameConfigurationFilePath, context.FileSystem.IsExecutableOversea);

            if (convertOnly)
            {
                context.Messenger.Send(InfoBarMessage.Information(SH.ServiceGameLaunchingEnsureGameResourceShouldNotConvert));
            }

            return;
        }

        using SentrySpanScope span = SentrySpanScope.StartOperation("game.convert", "game");
        span.SetData("game.convert_only", convertOnly);

        using (BlockDeferral<PackageConvertStatus> deferral = await context.ViewModel.CreateConvertBlockDeferralAsync().ConfigureAwait(false))
        {
            await EnsureGameResourceAsync(context, deferral.Progress).ConfigureAwait(false);
        }
    }

    private static bool ShouldConvert(BeforeLaunchExecutionContext context)
    {
        // Configuration file changed
        if (context.TryGetOption(LaunchExecutionOptionsKey.ChannelOptionsChanged, out bool changed) && changed)
        {
            return true;
        }

        if (context.TargetScheme.IsOversea ^ context.FileSystem.IsExecutableOversea)
        {
            return true;
        }

        if (!context.TargetScheme.IsOversea)
        {
            // [It's Bilibili channel xor PCGameSDK.dll exists] means we need to convert
            if (context.TargetScheme.Channel is ChannelType.Bili ^ File.Exists(context.FileSystem.PCGameSDKFilePath))
            {
                return true;
            }
        }

        return false;
    }

    private static async ValueTask EnsureGameResourceAsync(BeforeLaunchExecutionContext context, IProgress<PackageConvertStatus> progress)
    {
        string gameFolder = context.FileSystem.GameDirectory;

        if (!CheckDirectoryPermissions(gameFolder, out Exception? inner))
        {
            throw HutaoException.UnauthorizedAccess(SH.ServiceGameEnsureGameResourceInsufficientDirectoryPermissions, inner);
        }

        progress.Report(new(SH.ServiceGameEnsureGameResourceQueryResourceInformation));

        if (await context.HoyoPlay.TryGetBranchesAsync(context.CurrentScheme).ConfigureAwait(false) is not (true, { } currentBranches))
        {
            throw HutaoException.InvalidOperation(SH.FormatServiceGameLaunchExecutionGameResourceQueryIndexFailed("Current Branches"));
        }

        if (await context.HoyoPlay.TryGetBranchesAsync(context.TargetScheme).ConfigureAwait(false) is not (true, { } targetBranches))
        {
            throw HutaoException.InvalidOperation(SH.FormatServiceGameLaunchExecutionGameResourceQueryIndexFailed("Target Branches"));
        }

        if (await context.HoyoPlay.TryGetChannelSDKsAsync(context.TargetScheme).ConfigureAwait(false) is not (true, { } channelSdks))
        {
            throw HutaoException.InvalidOperation(SH.FormatServiceGameLaunchExecutionGameResourceQueryIndexFailed("Target Channel SDKs"));
        }

        if (await context.HoyoPlay.TryGetDeprecatedFileConfigurationsAsync(context.TargetScheme).ConfigureAwait(false) is not (true, { } deprecatedFileConfigs))
        {
            throw HutaoException.InvalidOperation(SH.FormatServiceGameLaunchExecutionGameResourceQueryIndexFailed("Target Deprecated File Configs"));
        }

        IHttpClientFactory httpClientFactory = context.ServiceProvider.GetRequiredService<IHttpClientFactory>();
        using (HttpClient httpClient = httpClientFactory.CreateClient(GamePackageService.HttpClientName))
        {
            ConversionTransaction transaction = new(gameFolder, Snap.Hutao.Remastered.Core.HutaoRuntime.GetDataServerCacheDirectory());
            PackageConverterContext converterContext = new(context.CurrentScheme, context.TargetScheme, context.FileSystem)
            {
                Transaction = transaction,
                HttpClient = httpClient,
                Progress = progress,
                CurrentBranch = currentBranches.GetMainBranch(context.CurrentScheme.GameId),
                TargetBranch = targetBranches.GetMainBranch(context.TargetScheme.GameId),
            };

            IPackageConverter packageConverter = context.ServiceProvider.GetRequiredService<IPackageConverter>();

            bool crossRegion = context.TargetScheme.IsOversea != context.FileSystem.IsExecutableOversea;
            try
            {
                if (crossRegion && !await packageConverter.EnsureGameResourceAsync(converterContext).ConfigureAwait(false))
                {
                    throw HutaoException.InvalidOperation(SH.ViewModelLaunchGameEnsureGameResourceFail);
                }

                PackageConverterDeprecationContext deprecationContext = new(httpClient, context.FileSystem,
                    channelSdks.GameChannelSDKs.SingleOrDefault(), deprecatedFileConfigs.DeprecatedFileConfigurations.SingleOrDefault())
                {
                    Transaction = transaction,
                };
                await packageConverter.EnsureDeprecatedFilesAndSDKAsync(deprecationContext).ConfigureAwait(false);

                context.ApplyChannelOptions?.Invoke(transaction);
                string staged = Path.Combine(transaction.NewStage(), "config.ini");
                File.Copy(context.FileSystem.GameConfigurationFilePath, staged);
                transaction.Move(staged, GameConfigurationFileService.GetBackupPath(context.TargetScheme.IsOversea));

                // Updating the stored path releases the old file system. Do it last.
                if (crossRegion)
                {
                    string executableName = context.TargetScheme.IsOversea ? GameConstants.GenshinImpactFileName : GameConstants.YuanShenFileName;
                    string newGamePath = Path.Combine(gameFolder, executableName);
                    if (!File.Exists(newGamePath))
                    {
                        throw new FileNotFoundException("转换后未找到目标游戏程序", newGamePath);
                    }

                    await context.TaskContext.SwitchToMainThreadAsync();
                    var entries = context.LaunchOptions.GamePathEntries.Value;
                    var selected = context.LaunchOptions.GamePathEntry.Value;
                    try
                    {
                        context.FileSystem = context.LaunchOptions.UnsafeForceUpdateGamePath(newGamePath, context.FileSystem);
                    }
                    catch
                    {
                        context.LaunchOptions.GamePathEntries.Value = entries;
                        context.LaunchOptions.GamePathEntry.Value = selected;
                        throw;
                    }
                }
            }
            catch (Exception failure)
            {
                transaction.Rollback(failure);
                throw;
            }

            transaction.Commit();
        }
    }

    private static bool CheckDirectoryPermissions(string folder, [NotNullWhen(false)] out Exception? exception)
    {
        if (!LocalSetting.Get(SettingKeys.LaunchOverridePackageConvertDirectoryPermissions, false))
        {
            try
            {
                Directory.CreateDirectory(folder);

                string tempFilePath = Path.Combine(folder, $"{Guid.NewGuid():N}.tmp");
                string tempFilePathMove = Path.Combine(folder, $"{Guid.NewGuid():N}.tmp");

                // Test create file
                using (SafeFileHandle handle = File.OpenHandle(tempFilePath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, preallocationSize: 32 * 1024))
                {
                    // Test write file
                    RandomAccess.Write(handle, "SNAP HUTAO DIRECTORY PERMISSION CHECK"u8, 0);
                    RandomAccess.FlushToDisk(handle);
                }

                // Test move file
                File.Move(tempFilePath, tempFilePathMove);

                // Test delete file
                File.Delete(tempFilePathMove);
            }
            catch (Exception ex)
            {
                exception = ex;
                return false;
            }
        }

        exception = null;
        return true;
    }
}

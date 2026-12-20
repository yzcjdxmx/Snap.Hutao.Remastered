// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using Snap.Hutao.Remastered.Service.Game.FileSystem;
using Snap.Hutao.Remastered.Service.Game.Package.Advanced.Model;
using Snap.Hutao.Remastered.Web.Hoyolab.Downloader;
using Snap.Hutao.Remastered.Web.Hoyolab.HoyoPlay.Connect.Branch;

namespace Snap.Hutao.Remastered.Service.Game.Package.Advanced;

public interface IGamePackageService
{
    ValueTask<bool> ExecuteOperationAsync(GamePackageOperationContext context);

    /// <summary>Pauses the operation that <paramref name="expected"/> belongs to. The new state arrives as a <see cref="GamePackageOperationReport.StateChanged"/> report.</summary>
    ValueTask CancelOperationAsync(GamePackageOperationState expected);

    /// <summary>Continues after a pause, a failure or a game-process pause, only if the state is still exactly <paramref name="expected"/>. A game pause ends only once the game is known to have exited; otherwise the state is published again.</summary>
    ValueTask ContinueOperationAsync(GamePackageOperationState expected);

    /// <summary>Clears only the game pause in <paramref name="expected"/>, once the game is known to have exited; otherwise the state is published again.</summary>
    ValueTask ResumeAfterGameProcessEndedAsync(GamePackageOperationState expected);

    ValueTask<SophonDecodedBuild?> DecodeManifestsAsync(IGameFileSystemView gameFileSystem, BranchWrapper? branch, CancellationToken token = default);

    ValueTask<SophonDecodedBuild?> DecodeManifestsAsync(IGameFileSystemView gameFileSystem, SophonBuild? build, CancellationToken token = default);

    ValueTask<SophonDecodedPatchBuild?> DecodeDiffManifestsAsync(IGameFileSystemView gameFileSystem, BranchWrapper? branch, CancellationToken token = default);

    ValueTask<SophonDecodedPatchBuild?> DecodeDiffManifestsAsync(IGameFileSystemView gameFileSystem, SophonPatchBuild? patchBuild, CancellationToken token = default);
}
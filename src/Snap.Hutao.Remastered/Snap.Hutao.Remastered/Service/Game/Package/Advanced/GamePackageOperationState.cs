// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

namespace Snap.Hutao.Remastered.Service.Game.Package.Advanced;

/// <summary>The pause and failure state of one operation, as the service holds it, published whole after every change.</summary>
/// <param name="OperationId">The operation this state belongs to.</param>
/// <param name="Version">Increases with every change of the service's state, so an older snapshot that arrives late can be dropped.</param>
/// <param name="IsUserPaused">The user paused the operation.</param>
/// <param name="IsGameProcessPaused">A running game holds the operation.</param>
/// <param name="GamePauseGeneration">Increases with each new game pause, so a command can tell the pause it answered from a later one.</param>
/// <param name="FailureReason">The failure that waits for Continue, or null.</param>
public readonly record struct GamePackageOperationState(
    long OperationId,
    long Version,
    bool IsUserPaused,
    bool IsGameProcessPaused,
    long GamePauseGeneration,
    string? FailureReason)
{
    public bool IsRetryableFailure { get => FailureReason is not null; }
}

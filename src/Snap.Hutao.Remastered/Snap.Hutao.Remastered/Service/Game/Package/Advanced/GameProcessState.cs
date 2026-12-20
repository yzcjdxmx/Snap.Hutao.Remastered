// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

namespace Snap.Hutao.Remastered.Service.Game.Package.Advanced;

// The result of a game process check. Unknown is a failed check: it proves neither that the game runs nor that it has exited.
internal enum GameProcessState
{
    NotRunning,
    Running,
    Unknown,
}

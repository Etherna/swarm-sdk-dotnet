// Copyright 2021-present Etherna SA
// This file is part of SwarmSDK.
//
// SwarmSDK is free software: you can redistribute it and/or modify it under the terms of the
// GNU Lesser General Public License as published by the Free Software Foundation,
// either version 3 of the License, or (at your option) any later version.
//
// SwarmSDK is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY;
// without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.
// See the GNU Lesser General Public License for more details.
//
// You should have received a copy of the GNU Lesser General Public License along with SwarmSDK.
// If not, see <https://www.gnu.org/licenses/>.

using Etherna.SwarmSdk.Models;
using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace Etherna.SwarmSdk.Stores
{
    /// <summary>
    /// A chunk store over an inner one, counting the reads of each chunk, where every read first waits for a gate
    /// chosen by its hash, with the token it received
    /// </summary>
    public sealed class GatedReadChunkStore(
        IChunkStore innerChunkStore,
        Func<SwarmHash, CancellationToken, Task> waitGate)
        : ReadOnlyChunkStoreBase, IChunkStore
    {
        // Properties.
        public ConcurrentDictionary<SwarmHash, int> Reads { get; } = new();

        // Methods.
        public Task<bool> AddAsync(SwarmChunk chunk, CancellationToken cancellationToken = default) =>
            innerChunkStore.AddAsync(chunk, cancellationToken);

        public override async Task<SwarmChunk> GetAsync(SwarmHash hash, CancellationToken cancellationToken = default)
        {
            Reads.AddOrUpdate(hash, 1, (_, reads) => reads + 1);
            await waitGate(hash, cancellationToken);
            return await innerChunkStore.GetAsync(hash, cancellationToken);
        }

        public Task<bool> RemoveAsync(SwarmHash hash, CancellationToken cancellationToken = default) =>
            innerChunkStore.RemoveAsync(hash, cancellationToken);
    }
}

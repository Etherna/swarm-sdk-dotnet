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
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Etherna.SwarmSdk.Stores
{
    /// <summary>
    /// A chunk store over memory keeping the last chunk written at an address, as a node can. It records the
    /// addresses written again with another payload: chunks padded with zeros hash to the address of the chunk unpadded
    /// </summary>
    public sealed class OverwritingChunkStore : ReadOnlyChunkStoreBase, IChunkStore
    {
        // Fields.
        private readonly ConcurrentDictionary<SwarmHash, SwarmChunk> chunks = new();

        // Properties.
        public ConcurrentBag<SwarmHash> ReplacedHashes { get; } = [];

        // Methods.
        public Task<bool> AddAsync(SwarmChunk chunk, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(chunk);

            var added = true;
            chunks.AddOrUpdate(chunk.Hash, chunk, (hash, previous) =>
            {
                added = false;
                if (!previous.GetFullPayload().Span.SequenceEqual(chunk.GetFullPayload().Span))
                    ReplacedHashes.Add(hash);
                return chunk;
            });
            return Task.FromResult(added);
        }

        public override Task<SwarmChunk> GetAsync(SwarmHash hash, CancellationToken cancellationToken = default) =>
            chunks.TryGetValue(hash, out var chunk) ?
                Task.FromResult(chunk) :
                throw new KeyNotFoundException($"Chunk {hash} not found");

        public Task<bool> RemoveAsync(SwarmHash hash, CancellationToken cancellationToken = default) =>
            Task.FromResult(chunks.TryRemove(hash, out _));
    }
}

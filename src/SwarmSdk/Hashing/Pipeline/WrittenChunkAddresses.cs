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
using System.Buffers.Binary;
using System.Collections.Generic;

namespace Etherna.SwarmSdk.Hashing.Pipeline
{
    /// <summary>
    /// The addresses of the chunks a pipeline run has written, shared by its store writers: a content that
    /// repeats a chunk stamps and writes it once.
    /// </summary>
    /// <remarks>
    /// An address is kept inline in the set, with no array of its own: 45 to 60 bytes per distinct chunk, with the room the set grows by.
    /// </remarks>
    internal sealed class WrittenChunkAddresses
    {
        // Fields.
        private readonly HashSet<Address> addresses = [];

        // Methods.
        /// <summary>
        /// Take an address to write: true the first time, false if the run has already taken it.
        /// </summary>
        public bool TryAdd(SwarmHash hash)
        {
            var span = hash.ToReadOnlyMemory().Span;
            var address = new Address(
                BinaryPrimitives.ReadUInt64LittleEndian(span),
                BinaryPrimitives.ReadUInt64LittleEndian(span[8..]),
                BinaryPrimitives.ReadUInt64LittleEndian(span[16..]),
                BinaryPrimitives.ReadUInt64LittleEndian(span[24..]));
            lock (addresses)
                return addresses.Add(address);
        }

        // Structs.
        private readonly record struct Address(ulong A, ulong B, ulong C, ulong D)
        {
            //an address is a hash, uniform past its first two bytes, which compaction steers to a bucket
            public override int GetHashCode() => (int)(A >> 32);
        }
    }
}

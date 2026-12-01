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
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Etherna.SwarmSdk.Stores
{
    /// <summary>
    /// A chunk store that can tell the overlay addresses of the Swarm nodes it reads its chunks through. The Prox
    /// redundancy strategy asks first the shards nearest to one of those nodes
    /// </summary>
    public interface IProximityAwareChunkStore
    {
        /// <summary>
        /// Get the overlay addresses of the nodes the store reads its chunks through
        /// </summary>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>The overlay addresses, none when the store reads through no node</returns>
        Task<IReadOnlyCollection<SwarmOverlayAddress>> GetNodeOverlaysAsync(CancellationToken cancellationToken = default);
    }
}

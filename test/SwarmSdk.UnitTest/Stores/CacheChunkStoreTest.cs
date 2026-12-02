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
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace Etherna.SwarmSdk.Stores
{
    public class CacheChunkStoreTest
    {
        // Tests.
        /// <summary>
        /// A chunk in the cache and one only in the source store, each asked twice
        /// </summary>
        [Fact]
        public async Task GetManyReadsARepeatedHashOnce()
        {
            // Setup.
            var sourceChunkStore = new ReadCountingChunkStore();
            var chunkStore = new CacheChunkStore(sourceChunkStore);
            var cachedChunk = SwarmCac.BuildFromData("5555555555555555555555555555555555555555555555555555555555555555", Encoding.UTF8.GetBytes("cached"));
            var sourceChunk = SwarmCac.BuildFromData("6666666666666666666666666666666666666666666666666666666666666666", Encoding.UTF8.GetBytes("source"));
            await chunkStore.AddAsync(cachedChunk);
            await sourceChunkStore.AddAsync(sourceChunk);

            // Run.
            var results = await chunkStore.GetAsync(
                [cachedChunk.Hash, sourceChunk.Hash, cachedChunk.Hash, sourceChunk.Hash]);

            // Assert.
            Assert.Equal(2, results.Count);
            Assert.Same(cachedChunk, results[cachedChunk.Hash]);
            Assert.Equal(sourceChunk.Hash, results[sourceChunk.Hash]?.Hash);
            Assert.False(sourceChunkStore.Reads.ContainsKey(cachedChunk.Hash));
            Assert.Equal(1, sourceChunkStore.Reads[sourceChunk.Hash]);
        }

        /// <summary>
        /// The cache holds as many chunks as the threshold asks: the source store is not read, and the chunk asked and
        /// not read is a key anyway
        /// </summary>
        [Fact]
        public async Task GetManyAnswersNullForAChunkNotReadWhenTheCacheReachesTheThreshold()
        {
            // Setup.
            var sourceChunkStore = new ReadCountingChunkStore();
            var chunkStore = new CacheChunkStore(sourceChunkStore);
            var cachedChunk = SwarmCac.BuildFromData("5555555555555555555555555555555555555555555555555555555555555555", Encoding.UTF8.GetBytes("cached"));
            var sourceChunk = SwarmCac.BuildFromData("6666666666666666666666666666666666666666666666666666666666666666", Encoding.UTF8.GetBytes("source"));
            await chunkStore.AddAsync(cachedChunk);
            await sourceChunkStore.AddAsync(sourceChunk);

            // Run.
            var results = await chunkStore.GetAsync([cachedChunk.Hash, sourceChunk.Hash], canReturnAfterSucceeded: 1);

            // Assert.
            Assert.Equal(2, results.Count);
            Assert.Same(cachedChunk, results[cachedChunk.Hash]);
            Assert.Null(results[sourceChunk.Hash]);
            Assert.Empty(sourceChunkStore.Reads);
        }

        [Fact]
        public async Task GetNodeOverlaysAnswersTheOnesOfTheSourceStore()
        {
            // Setup.
            SwarmOverlayAddress[] sourceNodeOverlays =
            [
                new("1111111111111111111111111111111111111111111111111111111111111111"),
                new("2222222222222222222222222222222222222222222222222222222222222222")
            ];
            var chunkStore = new CacheChunkStore(new NodeOverlayChunkStore(new MemoryChunkStore(), sourceNodeOverlays));

            // Run.
            var nodeOverlays = await chunkStore.GetNodeOverlaysAsync();

            // Assert.
            Assert.Equal(sourceNodeOverlays, nodeOverlays);
        }

        [Fact]
        public async Task GetNodeOverlaysAnswersNoneOverASourceStoreWithNoNode()
        {
            // Setup.
            var chunkStore = new CacheChunkStore(new MemoryChunkStore());

            // Run.
            var nodeOverlays = await chunkStore.GetNodeOverlaysAsync();

            // Assert.
            Assert.Empty(nodeOverlays);
        }
    }
}

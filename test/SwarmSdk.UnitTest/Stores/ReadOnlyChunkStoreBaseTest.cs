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

using Etherna.SwarmSdk.Exceptions;
using Etherna.SwarmSdk.Models;
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace Etherna.SwarmSdk.Stores
{
    public class ReadOnlyChunkStoreBaseTest
    {
        // Data.
        /// <summary>
        /// The read failures a store can answer with: an api error of the node, an infrastructure error,
        /// a request timeout. None of them means that the chunk is not found.
        /// </summary>
        public static IEnumerable<object[]> ReadFailures =>
        [
            [new SwarmSdkApiException("Internal Server Error", 500, "read chunk failed", new Dictionary<string, IEnumerable<string>>(), null)],
            [new InvalidOperationException("No healthy nodes found")],
            [new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout", new TimeoutException())]
        ];
        
        // Tests.
        /// <summary>
        /// The two failures of a missing chunk asked twice are one: the threshold of one more failure lets the read
        /// go on to the chunk asked after them. The missing chunk is a key, with a null value
        /// </summary>
        [Fact]
        public async Task GetManyCountsARepeatedHashOnceTowardTheThresholds()
        {
            // Setup.
            var chunkStore = new ReadCountingChunkStore();
            var chunk = SwarmCac.BuildFromData("3333333333333333333333333333333333333333333333333333333333333333", Encoding.UTF8.GetBytes("found"));
            await chunkStore.AddAsync(chunk);
            SwarmHash missingHash = "4444444444444444444444444444444444444444444444444444444444444444";

            // Run.
            var results = await chunkStore.GetAsync([missingHash, missingHash, chunk.Hash], canReturnAfterFailed: 2);

            // Assert.
            Assert.Equal(2, results.Count);
            Assert.Null(results[missingHash]);
            Assert.Equal(chunk.Hash, results[chunk.Hash]?.Hash);
            Assert.Equal(1, chunkStore.Reads[missingHash]);
        }

        /// <summary>
        /// The read of the first chunk pends, the two after it are found: the threshold of two chunks found returns, the
        /// pending read is cancelled, and its chunk is a key, with a null value
        /// </summary>
        [Fact]
        public async Task GetManyCancelsTheReadsLeftWhenItReturnsAtAThreshold()
        {
            // Setup.
            var innerChunkStore = new MemoryChunkStore();
            var firstChunk = SwarmCac.BuildFromData("1111111111111111111111111111111111111111111111111111111111111111", Encoding.UTF8.GetBytes("first"));
            var secondChunk = SwarmCac.BuildFromData("2222222222222222222222222222222222222222222222222222222222222222", Encoding.UTF8.GetBytes("second"));
            await innerChunkStore.AddAsync(firstChunk);
            await innerChunkStore.AddAsync(secondChunk);
            SwarmHash pendingHash = "4444444444444444444444444444444444444444444444444444444444444444";
            var chunkStore = new PendingReadChunkStore(innerChunkStore, (hash, _) => hash == pendingHash);

            // Run.
            var results = await chunkStore.GetAsync(
                [pendingHash, firstChunk.Hash, secondChunk.Hash], canReturnAfterSucceeded: 2);

            // Assert.
            Assert.Equal(3, results.Count);
            Assert.Null(results[pendingHash]);
            Assert.Equal(firstChunk.Hash, results[firstChunk.Hash]?.Hash);
            Assert.Equal(secondChunk.Hash, results[secondChunk.Hash]?.Hash);
            await chunkStore.PendingReadCancelled.WaitAsync(TimeSpan.FromSeconds(10));
        }

        [Fact]
        public async Task GetManyReadsARepeatedHashOnce()
        {
            // Setup.
            var chunkStore = new ReadCountingChunkStore();
            var firstChunk = SwarmCac.BuildFromData("1111111111111111111111111111111111111111111111111111111111111111", Encoding.UTF8.GetBytes("first"));
            var secondChunk = SwarmCac.BuildFromData("2222222222222222222222222222222222222222222222222222222222222222", Encoding.UTF8.GetBytes("second"));
            await chunkStore.AddAsync(firstChunk);
            await chunkStore.AddAsync(secondChunk);

            // Run.
            var results = await chunkStore.GetAsync(
                [firstChunk.Hash, firstChunk.Hash, secondChunk.Hash, firstChunk.Hash]);

            // Assert.
            Assert.Equal(2, results.Count);
            Assert.Equal(firstChunk.Hash, results[firstChunk.Hash]?.Hash);
            Assert.Equal(secondChunk.Hash, results[secondChunk.Hash]?.Hash);
            Assert.Equal(1, chunkStore.Reads[firstChunk.Hash]);
            Assert.Equal(1, chunkStore.Reads[secondChunk.Hash]);
        }

        [Fact]
        public async Task TryGetAnswersNullOnNotFoundChunk()
        {
            // Setup.
            var chunkStore = new ReadFailingChunkStore(new MemoryChunkStore(), SwarmHash.Zero, new InvalidOperationException());
            
            // Run.
            var chunk = await chunkStore.TryGetAsync("1231dd7f156bc47de7dadd3b0bac0ac07dcb47f45d3528192e9e25574c8744b9");
            
            // Assert.
            Assert.Null(chunk);
        }
        
        [Theory, MemberData(nameof(ReadFailures))]
        public async Task TryGetPropagatesReadFailure(Exception readFailure)
        {
            // Setup.
            var chunkStore = new ReadFailingChunkStore(new MemoryChunkStore(), SwarmHash.Zero, readFailure);
            
            // Run & Assert.
            var thrown = await Assert.ThrowsAnyAsync<Exception>(() => chunkStore.TryGetAsync(SwarmHash.Zero));
            Assert.Same(readFailure, thrown);
        }
    }
}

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

using Etherna.SwarmSdk.Hashing;
using Etherna.SwarmSdk.Hashing.Postage;
using Etherna.SwarmSdk.Hashing.Signer;
using Etherna.SwarmSdk.Manifest;
using Etherna.SwarmSdk.Models;
using Etherna.SwarmSdk.Stores;
using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;

namespace Etherna.SwarmSdk.Services
{
    public class FeedServiceTest
    {
        // Tests.
        /// <summary>
        /// A manifest points to a feed only with the hex of an owner and of a topic: one with a digit missing,
        /// completed with a digit, would be read as the feed of another owner or with another topic
        /// </summary>
        [Theory]
        [InlineData(EthAddress.AddressSize * 2, SwarmFeedTopic.TopicSize * 2, true)]
        [InlineData(EthAddress.AddressSize * 2 - 1, SwarmFeedTopic.TopicSize * 2, false)]
        [InlineData(EthAddress.AddressSize * 2, SwarmFeedTopic.TopicSize * 2 - 1, false)]
        public async Task TryDecodeFeedManifestAsyncReadsAFeedOnlyFromTheHexOfItsOwnerAndTopic(
            int ownerDigits,
            int topicDigits,
            bool isFeedManifest)
        {
            // Setup.
            var chunkStore = new MemoryChunkStore();
            var manifest = new WritableMantarayManifest(
                chunkStore,
                new PostageStamper(
                    new FakeSigner(),
                    new PostageStampIssuer(PostageBatch.MaxDepthInstance),
                    new MemoryStampStore()),
                RedundancyLevel.None,
                false,
                0,
                null);
            manifest.Add(
                MantarayManifestBase.RootPath,
                ManifestEntry.NewFile(
                    SwarmReference.PlainZero,
                    new Dictionary<string, string>
                    {
                        [FeedService.FeedMetadataEntryOwner] = new('a', ownerDigits),
                        [FeedService.FeedMetadataEntryTopic] = new('a', topicDigits),
                        [FeedService.FeedMetadataEntryType] = nameof(SwarmFeedType.Sequence)
                    }));
            var reference = await manifest.GetReferenceAsync(new Hasher());

            // Run.
            var feed = await new FeedService().TryDecodeFeedManifestAsync(
                ReferencedMantarayManifest.BuildNew(reference, chunkStore, RedundancyLevel.None));

            // Assert.
            Assert.Equal(isFeedManifest, feed is not null);
        }
    }
}

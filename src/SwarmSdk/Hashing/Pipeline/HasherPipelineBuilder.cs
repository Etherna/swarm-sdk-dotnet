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

using Etherna.SwarmSdk.Chunks;
using Etherna.SwarmSdk.Hashing.Postage;
using Etherna.SwarmSdk.Hashing.Signer;
using Etherna.SwarmSdk.Models;
using Etherna.SwarmSdk.Stores;
using System;
using System.Diagnostics.CodeAnalysis;

namespace Etherna.SwarmSdk.Hashing.Pipeline
{
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope")]
    public static class HasherPipelineBuilder
    {
        // Static builders.
        public static IHasherPipeline BuildNewHasherPipeline(
            IChunkStore chunkStore,
            IPostageStamper postageStamper,
            RedundancyLevel redundancyLevel,
            bool isEncrypted,
            ushort compactLevel,
            int? chunkConcurrency,
            bool readOnly = false,
            bool writeRepeatedChunksOnce = true)
        {
            ArgumentNullException.ThrowIfNull(postageStamper);

            /*
             * A content can repeat its chunks (zeros, sparse or periodic data), and the parities can equal one of
             * them: a run stamps and writes each address once, the first time it's produced, remembering the
             * addresses written for as long as it lasts. An application that knows its contents never repeat a
             * chunk can save that memory turning it off. The set is shared by the store writers of the data,
             * intermediate and parity chunks.
             */
            var writtenChunkAddresses = writeRepeatedChunksOnce && !readOnly ? new WrittenChunkAddresses() : null;

            //build stages
            var chunkAggregatorStage = new ChunkAggregatorPipelineStage(
                new ChunkParityGenerator(
                    redundancyLevel,
                    isEncrypted || compactLevel > 0,
                    new ChunkBmtPipelineStage(
                        0, //parities don't have an encryption key, so don't support chunks compaction (sig...)
                        false,
                        new ChunkStoreWriterPipelineStage(
                            chunkStore,
                            postageStamper,
                            null,
                            readOnly,
                            writtenChunkAddresses)),
                    Math.Max(chunkConcurrency ?? Environment.ProcessorCount, 1)),
                new ChunkReplicator(
                    redundancyLevel,
                    chunkStore,
                    postageStamper,
                    new PrivateKeySigner(SwarmSoc.ReplicasOwnerPrivateKey)),
                new ChunkBmtPipelineStage(
                    compactLevel,
                    isEncrypted,
                    new ChunkStoreWriterPipelineStage(
                        chunkStore,
                        postageStamper,
                        null,
                        readOnly,
                        writtenChunkAddresses)),
                readOnly);
                
            var storeWriterStage = new ChunkStoreWriterPipelineStage(
                chunkStore,
                postageStamper,
                chunkAggregatorStage,
                readOnly,
                writtenChunkAddresses);
                
            var bmtStage = new ChunkBmtPipelineStage(compactLevel, isEncrypted, storeWriterStage);
            
            return new ChunkFeederPipelineStage(bmtStage, chunkConcurrency);
        }
    }
}
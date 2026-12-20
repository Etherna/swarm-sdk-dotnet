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
using Etherna.SwarmSdk.Extensions;
using Etherna.SwarmSdk.Hashing;
using Etherna.SwarmSdk.Manifest;
using Etherna.SwarmSdk.Models;
using Etherna.SwarmSdk.Stores;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Etherna.SwarmSdk.Chunks
{
    public class ChunkTraverser(
        IReadOnlyChunkStore chunkStore)
    {
        // Public delegates.
        public delegate Task OnChunkFoundAsync(SwarmChunk chunk, SwarmShardReference shardReference);
        public delegate Task OnInvalidChunkFoundAsync(SwarmChunk chunk, SwarmShardReference shardReference);
        public delegate Task OnChunkNotFoundAsync(SwarmShardReference shardReference);
        
        // Methods.
        /// <summary>
        /// Traverse the content of a reference, identifying its root: a single owner chunk is the whole traversal,
        /// any other root is traversed as the chunk tree of a content, and when that content is a mantaray manifest
        /// node, what it references is traversed too
        /// </summary>
        /// <param name="rootReference">Root traversing chunk</param>
        public async Task TraverseAsync(
            SwarmReference rootReference,
            OnChunkFoundAsync? onChunkFound,
            OnInvalidChunkFoundAsync? onInvalidChunkFound,
            OnChunkNotFoundAsync? onChunkNotFound,
            RedundancyLevel redundancyLevel = RedundancyLevel.Insane,
            RedundancyStrategy redundancyStrategy = RedundancyStrategy.Data, 
            bool redundancyStrategyFallback = true,
            bool includeParities = false,
            CancellationToken cancellationToken = default)
        {
            onChunkFound ??= (_, _) => Task.CompletedTask;
            onInvalidChunkFound ??= (_, _) => Task.CompletedTask;
            onChunkNotFound ??= _ => Task.CompletedTask;
            
            // Upgrade redundancy strategy from None to Data.
            if (redundancyStrategy == RedundancyStrategy.None)
                redundancyStrategy = RedundancyStrategy.Data;
            
            // Resolve root chunk.
            var rootChunk = await TryGetChunkAsync(
                rootReference.Hash,
                redundancyLevel,
                cancellationToken).ConfigureAwait(false);
            var rootShardReference = new SwarmShardReference(rootReference, false);
            if (rootChunk == null)
            {
                await onChunkNotFound(rootShardReference).ConfigureAwait(false);
                return;
            }
            await onChunkFound(rootChunk, rootShardReference).ConfigureAwait(false);
            
            // A single owner chunk is the whole traversal, as bee does: don't enter the wrapped chunk.
            if (rootChunk is not SwarmCac rootCac)
                return;
            
            // Traverse the chunk tree at the root, a raw content or a manifest node of any size. The data loop
            // marks each dequeued reference as visited, the root included: start from an empty set.
            HashSet<SwarmReference> visitedReferences = [];
            await TraverseDataFromChunkHelperAsync(
                rootCac,
                rootReference,
                visitedReferences,
                onChunkFound,
                onChunkNotFound,
                redundancyStrategy,
                redundancyStrategyFallback,
                includeParities,
                cancellationToken).ConfigureAwait(false);
            
            // Identify if it is a manifest root node.
            var rootNode = new ReferencedMantarayNode(
                rootCac,
                rootReference,
                chunkStore,
                redundancyLevel,
                redundancyStrategy,
                redundancyStrategyFallback,
                null,
                NodeType.Edge);
            try
            {
                await rootNode.DecodeFromChunkAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidOperationException) //in case it's not a manifest
            {
                return;
            }
            catch (KeyNotFoundException e) when (!IsCausedByReadFailure(e))
            {
                //chunks of the tree are missing, and reported: what it is can't be told
                return;
            }

            // Traverse as manifest. The root is marked as visited, so a fork pointing back to it is skipped.
            await TraverseMantarayNodeFromDecodedHelperAsync(
                rootNode,
                visitedReferences,
                onChunkFound,
                onInvalidChunkFound,
                onChunkNotFound,
                redundancyLevel,
                redundancyStrategy,
                redundancyStrategyFallback,
                includeParities,
                cancellationToken).ConfigureAwait(false);
        }

        public async Task TraverseFromDataChunkAsync(
            SwarmReference reference,
            OnChunkFoundAsync? onChunkFound,
            OnChunkNotFoundAsync? onChunkNotFound,
            RedundancyLevel redundancyLevel,
            RedundancyStrategy redundancyStrategy, 
            bool redundancyStrategyFallback,
            bool includeParities,
            CancellationToken cancellationToken = default)
        {
            onChunkFound ??= (_, _) => Task.CompletedTask;
            onChunkNotFound ??= _ => Task.CompletedTask;

            // Upgrade redundancy strategy from None to Data.
            if (redundancyStrategy == RedundancyStrategy.None)
                redundancyStrategy = RedundancyStrategy.Data;

            // Read as data or intermediate chunk.
            await TraverseDataHelperAsync(
                reference,
                [],
                onChunkFound,
                onChunkNotFound,
                redundancyLevel,
                redundancyStrategy,
                redundancyStrategyFallback,
                includeParities,
                cancellationToken).ConfigureAwait(false);
        }
        
        public async Task TraverseFromMantarayManifestRootAsync(
            SwarmReference rootReference,
            OnChunkFoundAsync? onChunkFound,
            OnInvalidChunkFoundAsync? onInvalidChunkFound,
            OnChunkNotFoundAsync? onChunkNotFound,
            RedundancyLevel redundancyLevel,
            RedundancyStrategy redundancyStrategy, 
            bool redundancyStrategyFallback,
            bool includeParities,
            CancellationToken cancellationToken = default)
        {
            onChunkFound ??= (_, _) => Task.CompletedTask;
            onInvalidChunkFound ??= (_, _) => Task.CompletedTask;
            onChunkNotFound ??= _ => Task.CompletedTask;
            
            // Upgrade redundancy strategy from None to Data.
            if (redundancyStrategy == RedundancyStrategy.None)
                redundancyStrategy = RedundancyStrategy.Data;

            // Read as manifest.
            await TraverseMantarayNodeHelperAsync(
                rootReference,
                null,
                NodeType.Edge,
                [],
                onChunkFound,
                onInvalidChunkFound,
                onChunkNotFound,
                redundancyLevel,
                redundancyStrategy,
                redundancyStrategyFallback,
                includeParities,
                cancellationToken).ConfigureAwait(false);
        }

        public async Task TraverseFromMantarayNodeChunkAsync(
            SwarmReference nodeReference,
            NodeType nodeTypeFlags,
            OnChunkFoundAsync? onChunkFound,
            OnInvalidChunkFoundAsync? onInvalidChunkFound,
            OnChunkNotFoundAsync? onChunkNotFound,
            RedundancyLevel redundancyLevel,
            RedundancyStrategy redundancyStrategy, 
            bool redundancyStrategyFallback,
            bool includeParities,
            CancellationToken cancellationToken = default)
        {
            onChunkFound ??= (_, _) => Task.CompletedTask;
            onInvalidChunkFound ??= (_, _) => Task.CompletedTask;
            onChunkNotFound ??= _ => Task.CompletedTask;

            // Upgrade redundancy strategy from None to Data.
            if (redundancyStrategy == RedundancyStrategy.None)
                redundancyStrategy = RedundancyStrategy.Data;

            // Read as manifest node.
            await TraverseMantarayNodeHelperAsync(
                nodeReference,
                null,
                nodeTypeFlags,
                [],
                onChunkFound,
                onInvalidChunkFound,
                onChunkNotFound,
                redundancyLevel,
                redundancyStrategy,
                redundancyStrategyFallback,
                includeParities,
                cancellationToken).ConfigureAwait(false);
        }

        // Helpers.
        /// <summary>
        /// A not found of the parity decoder caused by a read failure: a read the store failed or didn't answer in
        /// time, not a missing chunk
        /// </summary>
        private static bool IsCausedByReadFailure(Exception exception)
        {
            for (var e = exception; e != null; e = e.InnerException)
                if (e is SwarmChunksNotFoundException { InnerException: not null })
                    return true;
            return false;
        }

        private async Task TraverseDataFromChunkHelperAsync(
            SwarmCac rootCac,
            SwarmReference rootReference,
            HashSet<SwarmReference> visitedReferences,
            OnChunkFoundAsync onChunkFound,
            OnChunkNotFoundAsync onChunkNotFound,
            RedundancyStrategy redundancyStrategy, 
            bool redundancyStrategyFallback,
            bool includeParities,
            CancellationToken cancellationToken)
        {
            Queue<(SwarmCac Chunk, SwarmReference Reference, ulong? ImpliedSpanLength)> chunkRefPairs = [];
            var hasher = new Hasher();
            
            // Run levels iteration starting from root chunk.
            chunkRefPairs.Enqueue((rootCac, rootReference, null));
            while (chunkRefPairs.Count > 0)
            {
                var (chunk, reference, impliedSpanLength) = chunkRefPairs.Dequeue();
                
                // Try to add the reference to visited refs. Continue if already present.
                if (!visitedReferences.Add(reference))
                    continue;
                
                // Decode chunk. A child must hold the span its parent implies for it, or the tree is malformed.
                var decodedChunk = chunk.Decode(reference, hasher);
                if (impliedSpanLength is { } parentSpanLength && decodedChunk.SpanLength != parentSpanLength)
                    throw new SwarmChunkFormatException(
                        reference.Hash,
                        $"Chunk {reference.Hash} span of {decodedChunk.SpanLength} bytes is not the {parentSpanLength} bytes its parent implies");
                
                // Skip iteration on data chunks.
                if (decodedChunk.IsDataChunk)
                    continue;
                
                // If intermediate chunk, extract child references.
                var intermediateChunk = (SwarmDecodedIntermediateCac)decodedChunk;
                var childReferences = intermediateChunk.ChildReferences;
                    
                // Run fetch and recover with parity asynchronously. The children not found are reported below; a read
                // failure the parities couldn't absorb propagates, as the cause of the not found.
                var decoder = new ChunkParityDecoder(childReferences, chunkStore);
                try
                {
                    await decoder.FetchAndRecoverAsync(
                        redundancyStrategy,
                        redundancyStrategyFallback,
                        forceFetchAllChunks: true,
                        forceRecoverParities: includeParities,
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                }
                catch (SwarmChunksNotFoundException e) when (!IsCausedByReadFailure(e)) { }
                
                // Try to iterate on child chunks from decoder.
                var dataReferenceIndex = 0;
                foreach (var childReference in childReferences.Where(r => !r.IsParity || includeParities))
                {
                    ulong? childSpanLength = null;
                    if (!childReference.IsParity)
                        childSpanLength = intermediateChunk.DataReferenceSpanLengths[dataReferenceIndex++];

                    // Try to get the chunk.
                    var childChunk = decoder.TryGetChunk(childReference.Reference.Hash);
                    if (childChunk == null)
                    {
                        await onChunkNotFound(childReference).ConfigureAwait(false);
                    }
                    else
                    {
                        await onChunkFound(childChunk, childReference).ConfigureAwait(false);

                        //a parity chunk is the erasure code of its siblings: no span, no references, nothing to walk
                        if (!childReference.IsParity)
                            chunkRefPairs.Enqueue((childChunk, childReference.Reference, childSpanLength));
                    }
                }
            }
        }
        
        private async Task TraverseDataHelperAsync(
            SwarmReference rootReference,
            HashSet<SwarmReference> visitedReferences,
            OnChunkFoundAsync onChunkFound,
            OnChunkNotFoundAsync onChunkNotFound,
            RedundancyLevel redundancyLevel,
            RedundancyStrategy redundancyStrategy, 
            bool redundancyStrategyFallback,
            bool includeParities,
            CancellationToken cancellationToken)
        {
            // Try resolve root chunk from reference.
            var rootChunk = await TryGetChunkAsync(
                rootReference.Hash,
                redundancyLevel,
                cancellationToken).ConfigureAwait(false);
            var rootShardReference = new SwarmShardReference(rootReference, false);
            if (rootChunk == null)
            {
                await onChunkNotFound(rootShardReference).ConfigureAwait(false);
                return;
            }
            await onChunkFound(rootChunk, rootShardReference).ConfigureAwait(false);
            
            // A single owner chunk is the whole traversal, as bee does: don't enter the wrapped chunk.
            if (rootChunk is not SwarmCac rootCac)
                return;
            
            await TraverseDataFromChunkHelperAsync(
                rootCac,
                rootReference,
                visitedReferences,
                onChunkFound,
                onChunkNotFound,
                redundancyStrategy,
                redundancyStrategyFallback,
                includeParities,
                cancellationToken).ConfigureAwait(false);
        }
        
        private async Task TraverseMantarayNodeFromDecodedHelperAsync(
            ReferencedMantarayNode manifestNode,
            HashSet<SwarmReference> visitedReferences,
            OnChunkFoundAsync onChunkFound,
            OnInvalidChunkFoundAsync onInvalidChunkFound,
            OnChunkNotFoundAsync onChunkNotFound,
            RedundancyLevel redundancyLevel,
            RedundancyStrategy redundancyStrategy, 
            bool redundancyStrategyFallback,
            bool includeParities,
            CancellationToken cancellationToken)
        {
            // Traverse forks.
            foreach (var fork in manifestNode.Forks.Values)
            {
                //skip already visited chunks
                if (visitedReferences.Contains(fork.Node.Reference))
                    continue;
                
                await TraverseMantarayNodeHelperAsync(
                    fork.Node.Reference,
                    fork.Node.Metadata,
                    fork.Node.NodeTypeFlags,
                    visitedReferences,
                    onChunkFound,
                    onInvalidChunkFound,
                    onChunkNotFound,
                    redundancyLevel,
                    redundancyStrategy,
                    redundancyStrategyFallback,
                    includeParities,
                    cancellationToken).ConfigureAwait(false);
            }
            
            // Traverse data.
            if (manifestNode.EntryReference.HasValue &&
                !SwarmReference.IsZero(manifestNode.EntryReference.Value) &&
                !visitedReferences.Contains(manifestNode.EntryReference.Value)) //skip already visited chunks
                await TraverseDataHelperAsync(
                    manifestNode.EntryReference.Value,
                    visitedReferences,
                    onChunkFound,
                    onChunkNotFound,
                    redundancyLevel,
                    redundancyStrategy,
                    redundancyStrategyFallback,
                    includeParities,
                    cancellationToken).ConfigureAwait(false);
        }
        
        private async Task TraverseMantarayNodeHelperAsync(
            SwarmReference reference,
            IReadOnlyDictionary<string, string>? metadata,
            NodeType nodeTypeFlags,
            HashSet<SwarmReference> visitedReferences,
            OnChunkFoundAsync onChunkFound,
            OnInvalidChunkFoundAsync onInvalidChunkFound,
            OnChunkNotFoundAsync onChunkNotFound,
            RedundancyLevel redundancyLevel,
            RedundancyStrategy redundancyStrategy, 
            bool redundancyStrategyFallback,
            bool includeParities,
            CancellationToken cancellationToken)
        {
            // Resolve node chunk.
            var nodeChunk = await TryGetChunkAsync(
                reference.Hash,
                redundancyLevel,
                cancellationToken).ConfigureAwait(false);
            var nodeShardReference = new SwarmShardReference(reference, false);
            if (nodeChunk == null)
            {
                visitedReferences.Add(reference);
                await onChunkNotFound(nodeShardReference).ConfigureAwait(false);
                return;
            }
            if (nodeChunk is not SwarmCac nodeCac) //soc is not a manifest node
            {
                visitedReferences.Add(reference);
                await onInvalidChunkFound(nodeChunk, nodeShardReference).ConfigureAwait(false);
                return;
            }
            await onChunkFound(nodeCac, nodeShardReference).ConfigureAwait(false);
            
            // Traverse the chunk tree of the node: with enough forks it spans more chunks than its root. The data
            // loop marks the node as visited, so a fork pointing back to it is skipped.
            await TraverseDataFromChunkHelperAsync(
                nodeCac,
                reference,
                visitedReferences,
                onChunkFound,
                onChunkNotFound,
                redundancyStrategy,
                redundancyStrategyFallback,
                includeParities,
                cancellationToken).ConfigureAwait(false);
            
            // Build and decode node.
            var manifestNode = new ReferencedMantarayNode(
                nodeCac,
                reference,
                chunkStore,
                redundancyLevel,
                redundancyStrategy,
                redundancyStrategyFallback,
                metadata,
                nodeTypeFlags);
            try
            {
                await manifestNode.DecodeFromChunkAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (KeyNotFoundException e) when (!IsCausedByReadFailure(e))
            {
                //chunks of the node are missing, and reported: its forks can't be read
                return;
            }
            
            await TraverseMantarayNodeFromDecodedHelperAsync(
                manifestNode,
                visitedReferences,
                onChunkFound,
                onInvalidChunkFound,
                onChunkNotFound,
                redundancyLevel,
                redundancyStrategy,
                redundancyStrategyFallback,
                includeParities,
                cancellationToken).ConfigureAwait(false);
        }
        
        private Task<SwarmChunk?> TryGetChunkAsync(
            SwarmHash hash,
            RedundancyLevel redundancyLevel,
            CancellationToken cancellationToken)
        {
            // Use chunk replica resolver if required.
            var leveledChunkStore = redundancyLevel == RedundancyLevel.None ?
                chunkStore :
                new ReplicaResolverChunkStore(chunkStore, redundancyLevel, new Hasher());
            
            return leveledChunkStore.TryGetAsync(hash, cancellationToken);
        }
    }
}
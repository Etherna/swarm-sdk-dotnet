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
using Etherna.SwarmSdk.Stores;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Etherna.SwarmSdk.Chunks
{
    /// <summary>
    /// Tries to recover data children of an intermediate chunk using redundancy.
    /// Class is not thread-safe, execute Fetch and Recovery in sequence.
    /// </summary>
    public sealed class ChunkParityDecoder
    {
        // Consts.
        private static readonly TimeSpan DefaultFetchTimeout = TimeSpan.FromSeconds(30);
        private static readonly Comparer<byte[]> DistanceComparer =
            Comparer<byte[]>.Create((x, y) => x.AsSpan().SequenceCompareTo(y));

        // Fields.
        private readonly IReadOnlyChunkStore chunkStore;
        private readonly Dictionary<SwarmHash, List<int>> hashIndexesMap = new(); //a content can repeat a chunk

        private readonly SwarmShardReference[] _shardReferences;
        private readonly byte[][] shardsBuffer; //byte[i] could be null when relative chunk is not present
        private readonly int[] fetchedLengths; //0 when the shard was not fetched: absent, or recovered
        private readonly bool[] requestedShards; //true when the shard was asked to the store
        private readonly List<Exception> readFailures = []; //the reads failed with an error or not answered in time

        private readonly int dataShardsAmount;
        private readonly TimeProvider timeProvider;

        // Constructor.
        public ChunkParityDecoder(
            ReadOnlySpan<byte> plainSpanData,
            bool encryptedDataReferences,
            IReadOnlyChunkStore chunkStore,
            TimeProvider? timeProvider = null)
            : this(SwarmCac.GetIntermediateReferencesFromSpanData(
                    plainSpanData[..SwarmCac.SpanSize],
                    plainSpanData[SwarmCac.SpanSize..],
                    encryptedDataReferences),
                chunkStore,
                timeProvider)
        { }

        public ChunkParityDecoder(
            IEnumerable<SwarmShardReference> shardReferences,
            IReadOnlyChunkStore chunkStore,
            TimeProvider? timeProvider = null)
        {
            ArgumentNullException.ThrowIfNull(shardReferences);

            this.chunkStore = chunkStore;
            this.timeProvider = timeProvider ?? TimeProvider.System;
            _shardReferences = shardReferences.ToArray();
            shardsBuffer = new byte[_shardReferences.Length][];
            fetchedLengths = new int[_shardReferences.Length];
            requestedShards = new bool[_shardReferences.Length];
            dataShardsAmount = _shardReferences.Count(r => !r.IsParity);

            for (var i = 0; i < _shardReferences.Length; i++)
            {
                var hash = _shardReferences[i].Reference.Hash;
                if (!hashIndexesMap.TryGetValue(hash, out var indexes))
                    hashIndexesMap[hash] = indexes = [];
                indexes.Add(i);
            }
        }

        // Properties.
        public bool AreDataChunksReady => shardsBuffer.Take(dataShardsAmount).All(s => s != null!);
        public bool IsRecoveryPerformed { get; private set; }
        public IReadOnlyList<SwarmShardReference> ShardReferences => _shardReferences;

        // Methods.
        public async Task AddChunksToStoreAsync(
            IChunkStore destinationStore,
            IEnumerable<SwarmHash> hashes,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(destinationStore);
            ArgumentNullException.ThrowIfNull(hashes);

            foreach (var hash in hashes)
            {
                var chunk = GetChunk(hash);
                await destinationStore.AddAsync(chunk, cancellationToken).ConfigureAwait(false);
            }
        }

        public async Task FetchAndRecoverAsync(
            RedundancyStrategy firstStrategy,
            bool strategyFallback,
            TimeSpan? customFetchTimeout = null,
            bool forceFetchAllChunks = false,
            bool forceRecoverParities = false,
            CancellationToken cancellationToken = default)
        {
            // Verify if recovery has already been completed with success.
            if (IsRecoveryPerformed)
                return;

            // Run fetch and proceed if succeeded.
            await FetchChunksAsync(
                firstStrategy,
                strategyFallback,
                customFetchTimeout,
                forceFetchAllChunks,
                cancellationToken).ConfigureAwait(false);

            // Run recovery.
            RecoverChunks(forceRecoverParities);
        }

        /// <summary>
        /// Retrieves missing chunks to perform redundancy recovery.
        /// </summary>
        /// <param name="firstStrategy">First strategy to try. None is not allowed</param>
        /// <param name="strategyFallback">When true and a strategy fails, fallback to try the next</param>
        /// <param name="customFetchTimeout">Optional custom timeout for each chunk read: a read that doesn't answer in time
        /// fails its shards, as a read that fails with an error</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <exception cref="SwarmChunksNotFoundException">No strategy obtained the data shards: it lists the shards
        /// asked and not obtained, and has as its cause the reads that failed with an error or didn't answer in time,
        /// the latter as a <see cref="TimeoutException"/></exception>
        public async Task FetchChunksAsync(
            RedundancyStrategy firstStrategy,
            bool strategyFallback,
            TimeSpan? customFetchTimeout = null,
            bool forceFetchAllChunks = false,
            CancellationToken cancellationToken = default)
        {
            // Verify if data chunks are already available.
            if (AreDataChunksReady)
                return;

            // Init chunk fetch tasks list with already found chunks.
            var fetchResults = shardsBuffer.Select(b => (bool?)(b != null! ? true : null)).ToArray();

            // Run redundancy strategies.
            /*
             * The reads a strategy leaves running when it fails go on into the next one, which waits for them instead
             * of asking their chunks again, as in bee. They are cancelled when the fetch ends.
             */
            var succeeded = false;
            var pendingFetches = new PendingFetches();
            using var fetchesCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            try
            {
                for (int s = (int)firstStrategy; !succeeded && s <= (int)RedundancyStrategy.Race; s++)
                {
                    var strategy = (RedundancyStrategy)s;

                    succeeded = await TryRunStrategyAsync(
                        strategy,
                        fetchResults,
                        pendingFetches,
                        customFetchTimeout,
                        forceFetchAllChunks,
                        fetchesCts.Token,
                        cancellationToken).ConfigureAwait(false);
                    if (!strategyFallback)
                        break;
                }
            }
            finally
            {
                await fetchesCts.CancelAsync().ConfigureAwait(false);
            }

            if (!succeeded)
                throw BuildChunksNotFoundException();
        }

        public async Task FetchWithoutStrategyAsync(
            SwarmReference[] fetchReferences,
            CancellationToken cancellationToken)
        {
            // Verify that fetching references are contained into shard references.
            if (fetchReferences.Except(_shardReferences.Select(r => r.Reference)).Any())
                throw new ArgumentException("Not all fetching references are contained into shard references");
            
            // Verify if required chunks are already available.
            var hashesToQuery = fetchReferences.Select(r => r.Hash)
                .Distinct()
                .Where(h => shardsBuffer[hashIndexesMap[h][0]] == null!)
                .ToArray();
            if (hashesToQuery.Length == 0)
                return;

            // Fetch chunks.
            foreach (var hash in hashesToQuery)
                foreach (var i in hashIndexesMap[hash])
                    requestedShards[i] = true;
            var results = await chunkStore.GetAsync(
                hashesToQuery,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            
            // Verify results.
            var missingChunks = false;
            foreach (var hash in hashesToQuery)
            {
                var chunk = results[hash];
                if (chunk != null)
                    StoreFetchedChunk(hash, chunk);
                else
                    missingChunks = true;
            }

            if (missingChunks)
                throw BuildChunksNotFoundException();
        }

        public SwarmCac GetChunk(SwarmHash hash) =>
            TryGetChunk(hash) ??
            throw new KeyNotFoundException("Chunk not available. Ensure fetch and recover have succeeded");

        /// <summary>
        /// Get all missing shards, from both data and parities
        /// </summary>
        public SwarmShardReference[] GetMissingShards() =>
            shardsBuffer
                .Zip(_shardReferences)
                .Where(zip => zip.First == null!)
                .Select(zip => zip.Second).ToArray();

        public bool HasChunk(SwarmHash hash)
        {
            if (!hashIndexesMap.TryGetValue(hash, out var indexes))
                return false;
            return shardsBuffer[indexes[0]] != null!;
        }

        /// <summary>
        /// Perform redundancy recovery.
        /// </summary>
        /// <param name="forceRecoverParities">When false skip recovery if all data chunks are present</param>
        public void RecoverChunks(bool forceRecoverParities)
        {
            // Verify if recovery has already been completed with success.
            if (IsRecoveryPerformed)
                return;

            // Verify if there are enough recovered shards.
            if (shardsBuffer.Count(b => b != null!) < dataShardsAmount)
                throw new InvalidOperationException("Not enough fetched shards");

            // If all data shards are not null, recovery is not needed.
            if (!forceRecoverParities && AreDataChunksReady)
                return;

            // Run actual recovery. Use Reed-Solomon erasure coding decoder to recover data shards.
            var reedSolomonEncoder = ReedSolomonEncoders.Get(dataShardsAmount, shardsBuffer.Length - dataShardsAmount);

            var shardsPresent = new bool[shardsBuffer.Length];

            try
            {
                for (int i = 0; i < shardsBuffer.Length; i++)
                {
                    if (shardsBuffer[i] == null!)
                        shardsBuffer[i] = new byte[SwarmCac.SpanDataSize];
                    else
                        shardsPresent[i] = true;
                }

                //decode missing shards
                reedSolomonEncoder.DecodeMissing(shardsBuffer, shardsPresent, 0, SwarmCac.SpanDataSize);
            }
            catch
            {
                // Restore missing chunks in buffer in case of error.
                for (int i = 0; i < shardsBuffer.Length; i++)
                    if (!shardsPresent[i])
                        shardsBuffer[i] = null!;

                throw;
            }

            // Return as succeeded.
            IsRecoveryPerformed = true;
        }

        public async Task<bool> TryFetchAndRecoverAsync(
            RedundancyStrategy firstStrategy,
            bool strategyFallback,
            TimeSpan? customFetchTimeout = null,
            bool forceFetchAllChunks = false,
            bool forceRecoverParities = false,
            CancellationToken cancellationToken = default)
        {
            try
            {
                await FetchAndRecoverAsync(
                    firstStrategy,
                    strategyFallback,
                    customFetchTimeout,
                    forceFetchAllChunks,
                    forceRecoverParities,
                    cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch (SwarmChunksNotFoundException)
            {
                return false;
            }
        }

        /// <summary>
        /// Try to retrieve enough missing chunks to perform redundancy recovery.
        /// </summary>
        /// <param name="firstStrategy">First strategy to try. None is not allowed</param>
        /// <param name="strategyFallback">When true and a strategy fails, fallback to try the next</param>
        /// <param name="customFetchTimeout">Optional custom timeout for each chunk read: a read that doesn't answer in time
        /// fails its shards, as a read that fails with an error</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>Succeeded recovery</returns>
        public async Task<bool> TryFetchChunksAsync(
            RedundancyStrategy firstStrategy,
            bool strategyFallback,
            TimeSpan? customFetchTimeout = null,
            bool forceFetchAllChunks = false,
            CancellationToken cancellationToken = default)
        {
            try
            {
                await FetchChunksAsync(
                    firstStrategy,
                    strategyFallback,
                    customFetchTimeout,
                    forceFetchAllChunks,
                    cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch (SwarmChunksNotFoundException)
            {
                return false;
            }
        }

        public SwarmCac? TryGetChunk(SwarmHash hash)
        {
            //the shards of a repeated chunk are filled together, with the same bytes: the first one tells. A chunk
            //repeated before the last data shard is a full one
            if (!hashIndexesMap.TryGetValue(hash, out var indexes) ||
                shardsBuffer[indexes[0]] == null!)
                return null;
            var i = indexes[0];

            // A fetched chunk is handed back as it was fetched: the padding of its buffer serves the recovery only.
            if (fetchedLengths[i] > 0)
                return new SwarmCac(hash, shardsBuffer[i].AsMemory(0, fetchedLengths[i]));

            // A recovered chunk fills its buffer. If is not last chunk, or if is encrypted, read it whole.
            if (i != dataShardsAmount - 1 || _shardReferences[i].Reference.IsEncrypted)
                return new SwarmCac(hash, shardsBuffer[i]);

            // Else, if is last chunk and not encrypted, try to remove possible padding. A span that is not the one of
            // a well formed chunk gives no length to cut at: the buffer is handed back whole, for the decode to refuse.
            ReadOnlySpan<byte> span = shardsBuffer[i].AsSpan()[..SwarmCac.SpanSize];
            var spanLength = SwarmCac.DecodedSpanToLength(SwarmCac.IsSpanEncoded(span) ? SwarmCac.DecodeSpan(span) : span);
            var redundancyLevel = SwarmCac.SpanToRedundancyLevel(span);

            var dataLength = SwarmCac.DataSize;
            if (spanLength <= SwarmCac.DataSize)
                dataLength = (int)spanLength;
            else if (Enum.IsDefined(redundancyLevel) &&
                     SwarmCac.TryGetIntermediateLayout(
                         spanLength, redundancyLevel, false, out var dataShards, out var parityShards, out _))
                dataLength = SwarmCac.CalculatePlainDataLength(dataShards, parityShards, false);

            return new SwarmCac(hash, shardsBuffer[i].AsMemory(0, SwarmCac.SpanSize + dataLength));
        }

        /// <summary>
        /// Try to perform redundancy recovery.
        /// </summary>
        /// <param name="forceRecoverParities">When false skip recovery if all data chunks are present</param>
        /// <returns>Succeeded recovery</returns>
        [SuppressMessage("Design", "CA1031:Do not catch general exception types")]
        public bool TryRecoverChunks(bool forceRecoverParities)
        {
            try
            {
                RecoverChunks(forceRecoverParities);
                return true;
            }
            catch
            {
                return false;
            }
        }

        // Helpers.

        /// <summary>
        /// Store a fetched chunk in every shard it is repeated in, padding its data with zeros up to SpanDataSize
        /// </summary>
        private void StoreFetchedChunk(SwarmHash hash, SwarmChunk chunk)
        {
            var payload = chunk.GetFullPayload();
            var spanData = new byte[SwarmCac.SpanDataSize];
            payload.CopyTo(spanData);
            foreach (var i in hashIndexesMap[hash])
            {
                shardsBuffer[i] = spanData;
                fetchedLengths[i] = payload.Length;
            }
        }

        /// <summary>
        /// The not found of the shards asked to the store and not obtained
        /// </summary>
        private SwarmChunksNotFoundException BuildChunksNotFoundException()
        {
            var missingShards = _shardReferences.Where((_, i) => requestedShards[i] && shardsBuffer[i] == null!).ToArray();
            return readFailures.Count switch
            {
                0 => new SwarmChunksNotFoundException(missingShards),
                1 => new SwarmChunksNotFoundException(
                    missingShards, SwarmChunksNotFoundException.BuildMessage(missingShards), readFailures[0]),
                _ => new SwarmChunksNotFoundException(
                    missingShards, SwarmChunksNotFoundException.BuildMessage(missingShards),
                    new AggregateException(readFailures))
            };
        }

        /// <summary>
        /// Read a chunk. A read that fails with an error gives no chunk and the error, and so does a read that doesn't
        /// answer in time, whose error is a <see cref="TimeoutException"/> naming the chunk and the bound: nothing says
        /// that the chunk doesn't exist. Only the cancellation of the token propagates
        /// </summary>
        [SuppressMessage("Design", "CA1031:Do not catch general exception types")]
        private async Task<(SwarmHash Hash, SwarmChunk? Chunk, Exception? Failure)> FetchChunkAsync(
            SwarmHash hash,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            using var timeoutCts = new CancellationTokenSource(timeout, timeProvider);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
            try
            {
                return (hash, await chunkStore.TryGetAsync(hash, linkedCts.Token).ConfigureAwait(false), null);
            }
            catch (OperationCanceledException e) when (
                timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                return (hash, null, new TimeoutException(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"The read of chunk {hash} did not complete within {timeout.TotalSeconds:0.###} s"),
                    e));
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                return (hash, null, e);
            }
        }

        /// <summary>
        /// The distance of a hash from the node nearest to it
        /// </summary>
        private static byte[] GetDistanceFromNearestNode(
            SwarmHash hash,
            IReadOnlyCollection<SwarmOverlayAddress> nodeOverlays)
        {
            byte[]? nearestDistance = null;
            foreach (var nodeOverlay in nodeOverlays)
            {
                var distance = hash.GetDistanceBytesFrom(nodeOverlay);
                if (nearestDistance is null || DistanceComparer.Compare(distance, nearestDistance) < 0)
                    nearestDistance = distance;
            }
            return nearestDistance!;
        }

        /// <summary>
        /// The hashes of the shards not tried yet nearest to the nodes, data or parity, as many as it takes to fill the
        /// shards the data shards miss, past the ones the reads still running can fill. A shard is as near as the node
        /// nearest to it, and a repeated chunk fills every shard it is in
        /// </summary>
        private SwarmHash[] SelectNearestShardHashes(
            bool?[] fetchResults,
            PendingFetches pendingFetches,
            IReadOnlyCollection<SwarmOverlayAddress> nodeOverlays)
        {
            //the reads of the strategies before still running can fill their shards
            var shardsToFill = dataShardsAmount - fetchResults.Count(r => r == true) -
                               pendingFetches.Hashes.Sum(h => hashIndexesMap[h].Count(i => fetchResults[i] == null));
            var selectedHashes = new List<SwarmHash>();
            foreach (var hash in _shardReferences
                         .Where((_, i) => fetchResults[i] == null)
                         .Select(r => r.Reference.Hash)
                         .Distinct()
                         .Where(h => !pendingFetches.Hashes.Contains(h))
                         .OrderBy(h => GetDistanceFromNearestNode(h, nodeOverlays), DistanceComparer))
            {
                if (shardsToFill <= 0)
                    break;
                selectedHashes.Add(hash);
                shardsToFill -= hashIndexesMap[hash].Count(i => fetchResults[i] == null);
            }
            return selectedHashes.ToArray();
        }

        /// <summary>
        /// The overlay addresses of the nodes the store reads through. A store that can't tell them fails the Prox
        /// strategy, as a store that fails to read them, whose error is a cause of the not found. Only the cancellation
        /// of the token propagates
        /// </summary>
        [SuppressMessage("Design", "CA1031:Do not catch general exception types")]
        private async Task<IReadOnlyCollection<SwarmOverlayAddress>> TryGetNodeOverlaysAsync(
            CancellationToken cancellationToken)
        {
            try
            {
                return chunkStore is IProximityAwareChunkStore proximityAwareChunkStore ?
                    await proximityAwareChunkStore.GetNodeOverlaysAsync(cancellationToken).ConfigureAwait(false) :
                    [];
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                readFailures.Add(e);
                return [];
            }
        }

        /// <summary>
        /// Common goal is to fetch at least as many chunks as the number of data shards.
        /// DATA strategy has a max error tolerance of zero.
        /// PROX strategy has a max error tolerance of zero, past the failures of the strategies before.
        /// RACE strategy has a max error tolerance of number of parity chunks.
        /// </summary>
        /// <returns>Succeeded result</returns>
        private async Task<bool> TryRunStrategyAsync(
            RedundancyStrategy strategy,
            bool?[] fetchResults,
            PendingFetches pendingFetches,
            TimeSpan? customFetchTimeout,
            bool forceFetchAllChunks,
            CancellationToken fetchesCancellationToken,
            CancellationToken cancellationToken)
        {
            // Define allowed errors and hashes to query, based on strategy.
            var allowedErrors = 0;
            SwarmHash[] hashesToQuery;

            switch (strategy)
            {
                case RedundancyStrategy.None:
                    throw new ArgumentException($"Strategy None is not allowed here", nameof(strategy));

                case RedundancyStrategy.Data: //only retrieve data shards
                    hashesToQuery = fetchResults
                        .Zip(_shardReferences.Where(sr => !sr.IsParity))
                        .Where(zip => zip.First == null)
                        .Select(zip => zip.Second.Reference.Hash)
                        .ToArray();
                    break;

                case RedundancyStrategy.Prox: //the shards nearest to the nodes, as many as the data shards miss
                    var nodeOverlays = await TryGetNodeOverlaysAsync(cancellationToken).ConfigureAwait(false);
                    if (nodeOverlays.Count == 0)
                        return false;
                    allowedErrors = fetchResults.Count(r => r == false); //no failure more than the strategies before
                    hashesToQuery = SelectNearestShardHashes(fetchResults, pendingFetches, nodeOverlays);
                    break;

                case RedundancyStrategy.Race:
                    allowedErrors = _shardReferences.Length - dataShardsAmount;
                    hashesToQuery = fetchResults
                        .Zip(_shardReferences)
                        .Where(zip => zip.First == null)
                        .Select(zip => zip.Second.Reference.Hash)
                        .ToArray();
                    break;

                default:
                    throw new ArgumentOutOfRangeException(nameof(strategy), strategy, null);
            }

            // Define and verify requirements.
            var succeededFetches = 0;
            var failedFetches = 0;
            foreach (var result in fetchResults)
            {
                switch (result)
                {
                    case true: succeededFetches++; break;
                    case false: failedFetches++; break;
                }
            }
            hashesToQuery = hashesToQuery.Distinct().Where(h => !pendingFetches.Hashes.Contains(h)).ToArray();
            if (hashesToQuery.Length == 0 && pendingFetches.Tasks.Count == 0)
                return succeededFetches >= dataShardsAmount;
            if (succeededFetches >= dataShardsAmount)
                return true;
            if (!forceFetchAllChunks && failedFetches > allowedErrors)
                return false;

            // Run chunks query. A repeated chunk is asked once, and counts for every shard it fills: the query stops as
            // soon as the shards obtained are enough, or the shards failed are more than the strategy allows. It waits
            // for its own reads and for the ones the strategies before left running, and leaves those still running to
            // the next strategy: the fetch cancels them when it ends. A read that doesn't answer in time, or that fails
            // with an error, fails its shards as a chunk not found, and the next strategy doesn't ask it again. The
            // errors, a timeout for a read not answered in time, are the cause of the not found, when no strategy
            // succeeds.
            foreach (var hash in hashesToQuery)
                foreach (var i in hashIndexesMap[hash])
                    requestedShards[i] = true;
            var fetchTimeout = customFetchTimeout ?? DefaultFetchTimeout;
            foreach (var hash in hashesToQuery)
                pendingFetches.Add(hash, FetchChunkAsync(hash, fetchTimeout, fetchesCancellationToken));

            while (pendingFetches.Tasks.Count > 0)
            {
                var completedTask = await Task.WhenAny(pendingFetches.Tasks).ConfigureAwait(false);
                var (hash, chunk, failure) = await completedTask.ConfigureAwait(false);
                pendingFetches.Remove(hash, completedTask);
                if (failure != null)
                    readFailures.Add(failure);

                // A chunk fills, or fails, every shard it is repeated in.
                var isCac = chunk is SwarmCac; //validate chunk is not null or SOC
                if (isCac)
                    StoreFetchedChunk(hash, chunk!);
                foreach (var shardIndex in hashIndexesMap[hash].Where(i => fetchResults[i] == null))
                {
                    fetchResults[shardIndex] = isCac;
                    if (isCac)
                        succeededFetches++;
                    else
                        failedFetches++;
                }

                if (succeededFetches >= dataShardsAmount)
                    return true;
                if (!forceFetchAllChunks && failedFetches > allowedErrors)
                    return false;
            }

            return succeededFetches >= dataShardsAmount;
        }

        // Classes.
        /// <summary>
        /// The reads of a fetch started and not processed yet, by the strategies before and the current one
        /// </summary>
        private sealed class PendingFetches
        {
            // Properties.
            public HashSet<SwarmHash> Hashes { get; } = [];
            public List<Task<(SwarmHash Hash, SwarmChunk? Chunk, Exception? Failure)>> Tasks { get; } = [];

            // Methods.
            public void Add(SwarmHash hash, Task<(SwarmHash Hash, SwarmChunk? Chunk, Exception? Failure)> task)
            {
                Hashes.Add(hash);
                Tasks.Add(task);
            }

            public void Remove(SwarmHash hash, Task<(SwarmHash Hash, SwarmChunk? Chunk, Exception? Failure)> task)
            {
                Hashes.Remove(hash);
                Tasks.Remove(task);
            }
        }
    }
}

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

using Etherna.SwarmSdk.Clients.Bee;
using Etherna.SwarmSdk.Clients.Beehive;
using Etherna.SwarmSdk.Exceptions;
using Etherna.SwarmSdk.Extensions;
using Etherna.SwarmSdk.Hashing.Signer;
using Etherna.SwarmSdk.Models;
using Etherna.SwarmSdk.Services;
using Etherna.SwarmSdk.Stores;
using Etherna.SwarmSdk.Tools;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Formats.Tar;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ChainState = Etherna.SwarmSdk.Models.ChainState;
using ChequebookBalance = Etherna.SwarmSdk.Models.ChequebookBalance;
using FileParameter = Etherna.SwarmSdk.Clients.Beehive.FileParameter;
using FileResponse = Etherna.SwarmSdk.Models.FileResponse;
using Loggers = Etherna.SwarmSdk.Models.Loggers;
using PostageBatch = Etherna.SwarmSdk.Models.PostageBatch;
using PostageProof = Etherna.SwarmSdk.Models.PostageProof;
using RedundancyLevel = Etherna.SwarmSdk.Models.RedundancyLevel;
using RedundancyStrategy = Etherna.SwarmSdk.Models.RedundancyStrategy;
using ReserveState = Etherna.SwarmSdk.Models.ReserveState;
using Settlement = Etherna.SwarmSdk.Models.Settlement;
using SwarmFeedType = Etherna.SwarmSdk.Models.SwarmFeedType;
using SwarmReference = Etherna.SwarmSdk.Models.SwarmReference;
using Verbosity = Etherna.SwarmSdk.Models.Verbosity;

namespace Etherna.SwarmSdk
{
    [SuppressMessage("Design", "CA1054:URI-like parameters should not be strings")]
    public class SwarmClient : ISwarmClient, IDisposable
    {
        // Consts.
        public const int ChunkStreamWSInternalBufferSize = 2 * ChunkStreamWSReceiveBufferSize + ChunkStreamWSSendBufferSize + 256 + 20;
        public const int ChunkStreamWSReceiveBufferSize = SwarmSoc.MaxSocSize;
        public const int ChunkStreamWSSendBufferSize = SwarmSoc.MaxSocSize;
        public const int DefaultPort = 1633;

        /// <summary>
        /// The message of the 400 a node answers to the read of a postage batch it knows, and that isn't usable yet
        /// </summary>
        private const string BatchNotUsableMessage = "batch not usable";
        private static readonly BzzValue MinChainPrice = BzzValue.FromPlurDecimal(1);
        private readonly double TimeSpanMaxSeconds = TimeSpan.MaxValue.TotalSeconds;

        // Fields.
        private readonly BeeGeneratedClient beeGeneratedClient = null!;
        private readonly BeehiveGeneratedClient beehiveGeneratedClient = null!;
        private readonly HttpClient httpClient;
        private readonly TimeProvider timeProvider;
        
        private bool disposed;

        // Constructor.
        public SwarmClient(
            Uri nodeUrl,
            SwarmClients apiCompatibility = SwarmClients.Bee,
            HttpClient? httpClient = null,
            bool isDryMode = false,
            SwarmClientTimeouts? timeouts = null,
            TimeProvider? timeProvider = null)
        {
            ArgumentNullException.ThrowIfNull(nodeUrl);
            
            Timeouts = timeouts ?? new SwarmClientTimeouts();
            this.timeProvider = timeProvider ?? TimeProvider.System;

            // The HttpClient timeout is the outer net of every call: shorter than a bound, it would end the call
            // before its bound. The client built here takes the longest bound; one passed in must reach it.
            if (httpClient is null)
                this.httpClient = new HttpClient { Timeout = Timeouts.Longest };
            else
            {
                if (httpClient.Timeout != Timeout.InfiniteTimeSpan)
                {
                    var exceeding = Timeouts.Bounds.FirstOrDefault(
                        b => b.Value == Timeout.InfiniteTimeSpan || b.Value > httpClient.Timeout);
                    if (exceeding.Key is not null)
                        throw new ArgumentException(
                            $"The HttpClient timeout ({httpClient.Timeout}) is shorter than the {exceeding.Key} bound ({exceeding.Value})",
                            nameof(httpClient));
                }
                this.httpClient = httpClient;
            }

            // A generated client deserializes the answers its API definition documents, errors included. It keeps their
            // body for the exception it throws only when it reads them as strings.
            ApiCompatibility = apiCompatibility;
            switch (apiCompatibility)
            {
                case SwarmClients.Bee:
                    beeGeneratedClient = new BeeGeneratedClient(this.httpClient)
                    {
                        BaseUrl = nodeUrl.ToString(),
                        ReadResponseAsString = true
                    };
                    break;
                case SwarmClients.Beehive:
                    beehiveGeneratedClient = new BeehiveGeneratedClient(nodeUrl.ToString(), this.httpClient)
                    {
                        ReadResponseAsString = true
                    };
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(apiCompatibility), apiCompatibility, null);
            }
            IsDryMode = isDryMode;
            NodeUrl = nodeUrl;
        }

        // Dispose.
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (disposed) return;

            // Dispose managed resources.
            if (disposing)
                httpClient.Dispose();

            disposed = true;
        }

        // Properties.
        public SwarmClients ApiCompatibility { get; }
        public bool IsDryMode { get; }
        public Uri NodeUrl { get; }
        public SwarmClientTimeouts Timeouts { get; }
        
        // Methods.
        public async Task<Dictionary<string, Account>> AccountingAsync(
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    return (await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.AccountingAsync(ct),
                        cancellationToken).ConfigureAwait(false)).PeerData
                        .ToDictionary(
                            i => i.Key,
                            i => new Account(
                                Balance: BzzValue.FromPlurString(i.Value.Balance),
                                ConsumedBalance: BzzValue.FromPlurString(i.Value.ConsumedBalance),
                                CurrentThresholdReceived: BzzValue.FromPlurString(i.Value.CurrentThresholdReceived),
                                CurrentThresholdGiven: BzzValue.FromPlurString(i.Value.CurrentThresholdGiven),
                                ThresholdGiven: BzzValue.FromPlurString(i.Value.ThresholdGiven),
                                ThresholdReceived: BzzValue.FromPlurString(i.Value.ThresholdReceived),
                                SurplusBalance: BzzValue.FromPlurString(i.Value.SurplusBalance),
                                ReservedBalance: BzzValue.FromPlurString(i.Value.ReservedBalance),
                                ShadowReservedBalance: BzzValue.FromPlurString(i.Value.ShadowReservedBalance),
                                GhostBalance: BzzValue.FromPlurString(i.Value.GhostBalance)));
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<(PostageBatchId BatchId, EthTxHash TxHash)> BuyPostageBatchAsync(
            BzzValue amount,
            int depth,
            string? label = null,
            bool? immutable = null,
            ulong? gasLimit = null,
            XDaiValue? gasPrice = null,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return (PostageBatchId.Zero, EthTxHash.Zero);

            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var result = await RunBoundedAsync(
                        Timeouts.TransactionWait,
                        ct => beeGeneratedClient.StampsPostAsync(
                            amount: amount.ToPlurString(),
                            depth: depth,
                            label: label,
                            immutable: immutable,
                            gas_limit: gasLimit,
                            gas_price: gasPrice?.ToWeiString(),
                            cancellationToken: ct),
                        cancellationToken).ConfigureAwait(false);
                    return (result.BatchID, result.TxHash);
                }
                case SwarmClients.Beehive:
                {
                    var result = await RunBoundedAsync(
                        Timeouts.TransactionWait,
                        ct => beehiveGeneratedClient.StampsPostAsync(
                            amount: amount.ToPlurString(),
                            depth: depth,
                            label: label,
                            immutable: immutable,
                            gas_Limit: gasLimit,
                            gas_Price: gasPrice?.ToWeiString(),
                            cancellationToken: ct),
                        cancellationToken).ConfigureAwait(false);
                    return (result.BatchID, result.TxHash);
                }
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<EthTxHash> CashoutChequeForPeerAsync(
            string peerId,
            XDaiValue? gasPrice = null,
            ulong? gasLimit = null,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return EthTxHash.Zero;
            
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    return (await RunBoundedAsync(
                        Timeouts.TransactionSend,
                        ct => beeGeneratedClient.ChequebookCashoutPostAsync(
                            peerId,
                            gasPrice?.ToWeiString(),
                            gasLimit,
                            ct),
                        cancellationToken).ConfigureAwait(false)).TransactionHash;
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async IAsyncEnumerable<CheckPinsResult> CheckAllPinsAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            // The node writes the line of a pinned reference once it has checked it, for hours on a large node:
            // the bound is on the wait for the answer and for each line, never on the whole stream.
            using var response = await RunBoundedAsync(
                Timeouts.ContentTransfer,
                ct => SendPinsCheckRequestAsync(null, ct),
                cancellationToken).ConfigureAwait(false);
            using var reader = new StreamReader(
                await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false));

            while (await RunBoundedAsync(
                       Timeouts.ContentTransfer,
                       ct => reader.ReadLineAsync(ct).AsTask(),
                       cancellationToken).ConfigureAwait(false) is { } line)
                yield return ReadPinsCheckLine(line, response);
        }

        public async Task<CheckPinsResult> CheckPinsAsync(
            SwarmReference reference,
            CancellationToken cancellationToken = default)
        {
            return await RunBoundedAsync(
                Timeouts.ContentTransfer,
                async ct =>
                {
                    //the answer is the stream of a check of every pinned reference, with the line of this one only
                    using var response = await SendPinsCheckRequestAsync(reference, ct).ConfigureAwait(false);
                    using var reader = new StreamReader(
                        await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false));
                    return ReadPinsCheckLine(
                        await reader.ReadLineAsync(ct).ConfigureAwait(false),
                        response);
                },
                cancellationToken).ConfigureAwait(false);
        }
        
        public async Task ChunksBulkUploadAsync(
            SwarmChunk[] chunks,
            PostageBatchId batchId,
            int maxUploadAttempts = 1,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(chunks);

            if (IsDryMode)
                return;

            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    foreach (var chunk in chunks)
                    {
                        // Re-sending an already-stamped chunk is idempotent, so each push can be retried safely.
                        var chunkPayload = chunk.GetFullPayloadToByteArray();
                        await UploadRetrier.ExecuteWithRetryAsync(
                            async attemptCt =>
                            {
                                using var memoryStream = new MemoryStream(chunkPayload);
                                await UploadChunkAsync(
                                    memoryStream,
                                    batchId,
                                    cancellationToken: attemptCt).ConfigureAwait(false);
                            },
                            maxAttempts: maxUploadAttempts,
                            timeProvider: timeProvider,
                            cancellationToken: cancellationToken).ConfigureAwait(false);
                    }
                    break;
                }
                case SwarmClients.Beehive:
                {
                    // Build payload.
                    List<byte> payload = [];
                    foreach (var chunk in chunks)
                    {
                        var chunkBytes = chunk.GetFullPayload();
                        var chunkSizeByteArray = BitConverter.GetBytes((ushort)chunkBytes.Length);

                        //chunk size
                        payload.AddRange(chunkSizeByteArray);

                        //chunk data
                        payload.AddRange(chunkBytes.Span);

                        //check hash
                        payload.AddRange(chunk.Hash.ToByteArray());
                    }

                    var byteArrayPayload = payload.ToArray();

                    // Upload stream. The payload is rebuilt on each attempt because the stream is consumed by the send.
                    await UploadRetrier.ExecuteWithRetryAsync(
                        async attemptCt =>
                        {
                            using var memoryStream = new MemoryStream(byteArrayPayload);
                            await RunBoundedAsync(
                                Timeouts.ContentTransfer,
                                ct => beehiveGeneratedClient.Ev1ChunksBulkUploadAsync(
                                    swarm_Postage_Batch_Id: batchId.ToString(),
                                    memoryStream,
                                    cancellationToken: ct),
                                attemptCt).ConfigureAwait(false);
                        },
                        maxAttempts: maxUploadAttempts,
                        timeProvider: timeProvider,
                        cancellationToken: cancellationToken).ConfigureAwait(false);

                    break;
                }
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<SwarmOverlayAddress> ConnectToPeerAsync(
            string peerAddress,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return SwarmOverlayAddress.Zero;

            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    //a dial to the peer: libp2p bounds it at 15 s, bee's handshake at 15 s more
                    return (await RunBoundedAsync(
                        Timeouts.PeerDial,
                        ct => beeGeneratedClient.ConnectAsync(peerAddress, ct),
                        cancellationToken).ConfigureAwait(false))
                        .Address1;
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<bool> CreatePinAsync(
            SwarmReference reference,
            RedundancyLevel? redundancyLevel = null,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return false;

            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    try
                    {
                        await RunBoundedAsync(
                            Timeouts.ContentTransfer,
                            ct => beeGeneratedClient.PinsPostAsync(
                                reference: reference.ToString(),
                                swarm_redundancy_level: (SwarmRedundancyLevel?)redundancyLevel,
                                cancellationToken: ct),
                            cancellationToken).ConfigureAwait(false);
                        return true;
                    }
                    catch (SwarmSdkApiException e) when (e.StatusCode == 404)
                    {
                        return false;
                    }
                }
                case SwarmClients.Beehive:
                {
                    try
                    {
                        await RunBoundedAsync(
                            Timeouts.ContentTransfer,
                            ct => beehiveGeneratedClient.PinsPostAsync(reference.ToString(), ct),
                            cancellationToken).ConfigureAwait(false);
                        return true;
                    }
                    catch (SwarmSdkApiException e) when (e.StatusCode == 404)
                    {
                        return false;
                    }
                }
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<TagInfo> CreateTagAsync(
            SwarmHash hash,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return new TagInfo(new TagId(0), "", DateTimeOffset.UtcNow, 0, 0, 0, 0, 0);
            
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.TagsPostAsync(
                            ct),
                        cancellationToken).ConfigureAwait(false);
                    return new TagInfo(
                        Id: new TagId(response.Uid),
                        Address: response.Address,
                        StartedAt: response.StartedAt,
                        Split: response.Split,
                        Seen: response.Seen,
                        Stored: response.Stored,
                        Sent: response.Sent,
                        Synced: response.Synced);
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<DebugChunkStore> DebugChunkStoreAsync(CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    var response = await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.DebugstoreAsync(
                            ct),
                        cancellationToken).ConfigureAwait(false);
                    return new DebugChunkStore(
                        new DebugChunkStoreUpload(
                            TotalUploaded: response.Upload.TotalUploaded,
                            TotalSynced: response.Upload.TotalSynced,
                            PendingUpload: response.Upload.PendingUpload),
                        new DebugChunkStorePinning(
                            TotalCollections: response.Pinning.TotalCollections,
                            TotalChunks: response.Pinning.TotalChunks),
                        new DebugChunkStoreCache(
                            Size: response.Cache.Size,
                            Capacity: response.Cache.Capacity),
                        new DebugChunkStoreReserve(
                            SizeWithinRadius: response.Reserve.SizeWithinRadius,
                            TotalSize: response.Reserve.TotalSize,
                            Capacity: response.Reserve.Capacity,
                            LastBinIDs: response.Reserve.LastBinIDs,
                            Epoch: response.Reserve.Epoch),
                        new DebugChunkStoreChunkStore(
                            TotalChunks: response.ChunkStore.TotalChunks,
                            SharedSlots: response.ChunkStore.SharedSlots,
                            ReferenceCount: response.ChunkStore.ReferenceCount));
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public Task DeletePeerAsync(
            string peerAddress,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return Task.CompletedTask;
            
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    return RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.PeersDeleteAsync(peerAddress, ct),
                        cancellationToken);
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public Task DeletePinAsync(
            SwarmReference reference,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return Task.CompletedTask;
            
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    return RunBoundedAsync(
                        Timeouts.ContentTransfer,
                        ct => beeGeneratedClient.PinsDeleteAsync(reference.ToString(), ct),
                        cancellationToken);
                case SwarmClients.Beehive:
                    return RunBoundedAsync(
                        Timeouts.ContentTransfer,
                        ct => beehiveGeneratedClient.PinsDeleteAsync(reference.ToString(), ct),
                        cancellationToken);
                default:
                    throw new InvalidOperationException();
            }
        }

        public Task DeleteTagAsync(
            TagId id,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return Task.CompletedTask;
            
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    return RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.TagsDeleteAsync(
                            id: id.Value,
                            cancellationToken: ct),
                        cancellationToken);
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<EthTxHash> DeleteTransactionAsync(
            EthTxHash txHash,
            XDaiValue? gasPrice = null,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return txHash;
            
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    return (await RunBoundedAsync(
                        Timeouts.TransactionSend,
                        ct => beeGeneratedClient.TransactionsDeleteAsync(
                            txHash.ToString(),
                            gasPrice?.ToWeiString(),
                            ct),
                        cancellationToken).ConfigureAwait(false)).TransactionHash;
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<EthTxHash> DepositIntoChequebookAsync(
            BzzValue amount,
            XDaiValue? gasPrice = null,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return EthTxHash.Zero;
            
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    return (await RunBoundedAsync(
                        Timeouts.TransactionSend,
                        ct => beeGeneratedClient.ChequebookDepositAsync(
                            amount.ToPlurString(),
                            gasPrice?.ToWeiString(),
                            ct),
                        cancellationToken).ConfigureAwait(false)).TransactionHash;
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<EthTxHash> DilutePostageBatchAsync(
            PostageBatchId batchId,
            int depth,
            XDaiValue? gasPrice = null,
            ulong? gasLimit = null,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return EthTxHash.Zero;
            
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    return (await RunBoundedAsync(
                        Timeouts.TransactionWait,
                        ct => beeGeneratedClient.StampsDiluteAsync(
                            batch_id: batchId.ToString(),
                            depth: depth,
                            gas_price: gasPrice?.ToWeiString(),
                            gas_limit: gasLimit,
                            cancellationToken: ct),
                        cancellationToken).ConfigureAwait(false)).TxHash;
                case SwarmClients.Beehive:
                    return (await RunBoundedAsync(
                        Timeouts.TransactionWait,
                        ct => beehiveGeneratedClient.StampsDiluteAsync(
                            batchId: batchId.ToString(),
                            depth: depth,
                            gas_Limit: gasLimit,
                            gas_Price: gasPrice?.ToWeiString(),
                            cancellationToken: ct),
                        cancellationToken).ConfigureAwait(false)).TxHash;
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<EnvelopeResponse> EnvelopeAsync(
            string address,
            PostageBatchId batchId,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return new EnvelopeResponse(
                    EthAddress.Zero,
                    new PostageBucketIndex(0, 0),
                    DateTimeOffset.UtcNow,
                    Array.Empty<byte>());
            
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.EnvelopeAsync(
                            address: address,
                            swarm_postage_batch_id: batchId.ToString(),
                            cancellationToken: ct),
                        cancellationToken).ConfigureAwait(false);
                    return new(
                        response.Issuer,
                        PostageBucketIndex.BuildFromByteArray(response.Index.HexToByteArray()),
                        response.Timestamp.HexToByteArray().UnixTimeNanosecondsToDateTimeOffset(),
                        response.Signature.HexToByteArray());
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<PeerBalance[]> GetAllBalancesAsync(
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.BalancesGetAsync(ct),
                        cancellationToken).ConfigureAwait(false);
                    return response.Balances1.Select(b => new PeerBalance(
                        Peer: b.Peer,
                        Balance: BzzValue.FromPlurString(b.Balance1),
                        ThresholdGiven: BzzValue.FromPlurString(b.Thresholdgiven),
                        ThresholdReceived: BzzValue.FromPlurString(b.Thresholdreceived))).ToArray();
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<ChequebookCheque[]> GetAllChequebookChequesAsync(
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.ChequebookChequeGetAsync(ct),
                        cancellationToken).ConfigureAwait(false);
                    return response.Lastcheques.Select(c =>
                            new ChequebookCheque(
                                peer: c.Peer,
                                lastReceived: c.Lastreceived is not null ? new ChequePayment(
                                    beneficiary: c.Lastreceived.Beneficiary,
                                    chequebook: c.Lastreceived.Chequebook,
                                    payout: BzzValue.FromPlurString(c.Lastreceived.Payout)) : null,
                                lastSent: c.Lastsent is not null ? new ChequePayment(
                                    beneficiary: c.Lastsent.Beneficiary,
                                    chequebook: c.Lastsent.Chequebook,
                                    payout: BzzValue.FromPlurString(c.Lastsent.Payout)) : null))
                        .ToArray();
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<IEnumerable<PeerBalance>> GetAllConsumedBalancesAsync(
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.ConsumedGetAsync(ct),
                        cancellationToken).ConfigureAwait(false);
                    return response.Balances1.Select(b => new PeerBalance(
                        Peer: b.Peer,
                        Balance: BzzValue.FromPlurString(b.Balance1),
                        ThresholdReceived: BzzValue.FromPlurString(b.Thresholdreceived),
                        ThresholdGiven: BzzValue.FromPlurString(b.Thresholdgiven)
                    ));
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<(string Address, bool FullNode)[]> GetAllPeerAddressesAsync(CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    return (await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.PeersGetAsync(ct),
                        cancellationToken).ConfigureAwait(false)).Peers1
                        .Select(i => (i.Address, i.FullNode)).ToArray();
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<SwarmReference[]> GetAllPinsAsync(CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Listing,
                        ct => beeGeneratedClient.PinsGetAsync(ct),
                        cancellationToken).ConfigureAwait(false);
                    return (response.References ?? []).Select(h => new SwarmReference(h)).ToArray();
                }
                case SwarmClients.Beehive:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Listing,
                        ct => beehiveGeneratedClient.PinsGetAsync(ct),
                        cancellationToken).ConfigureAwait(false);
                    return response.References.Select(h => new SwarmReference(h)).ToArray();
                }
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<Settlement> GetAllSettlementsAsync(CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.SettlementsGetAsync(ct),
                        cancellationToken).ConfigureAwait(false);
                    return new Settlement(
                        totalReceived: BzzValue.FromPlurString(response.TotalReceived),
                        totalSent: BzzValue.FromPlurString(response.TotalSent),
                        settlements: response.Settlements1
                            .Select(s => new SettlementData(
                                peer: s.Peer,
                                received: BzzValue.FromPlurString(s.Received),
                                sent: BzzValue.FromPlurString(s.Sent))));
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<Settlement> GetAllTimeSettlementsAsync(CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.TimesettlementsAsync(ct),
                        cancellationToken).ConfigureAwait(false);
                    return new Settlement(
                        totalReceived: BzzValue.FromPlurString(response.TotalReceived),
                        totalSent: BzzValue.FromPlurString(response.TotalSent),
                        settlements: response.Settlements1
                            .Select(s => new SettlementData(
                                peer: s.Peer,
                                received: BzzValue.FromPlurString(s.Received),
                                sent: BzzValue.FromPlurString(s.Sent))));
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<PeerBalance> GetBalanceWithPeerAsync(
            string peerAddress,
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    var response = await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.BalancesGetAsync(peerAddress, ct),
                        cancellationToken).ConfigureAwait(false);
                    return new PeerBalance(
                        Peer: response.Peer,
                        Balance: BzzValue.FromPlurString(response.Balance1),
                        ThresholdReceived: BzzValue.FromPlurString(response.Thresholdreceived),
                        ThresholdGiven: BzzValue.FromPlurString(response.Thresholdgiven));
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<Stream> GetBytesAsync(
            SwarmReference reference,
            bool? cache = null,
            RedundancyLevel? redundancyLevel = null,
            RedundancyStrategy? redundancyStrategy = null,
            bool? redundancyFallbackMode = null,
            string? chunkRetrievalTimeout = null,
            int? lookaheadBufferSize = null,
            long? actTimestamp = null,
            string? actPublisher = null,
            string? actHistoryAddress = null, 
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    return (await RunBoundedAsync(
                        Timeouts.ChunkRetrieval,
                        ct => beeGeneratedClient.BytesGetAsync(
                            address: reference.ToString(),
                            swarm_cache: cache,
                            swarm_redundancy_strategy: (SwarmRedundancyStrategy?)redundancyStrategy,
                            swarm_redundancy_fallback_mode: redundancyFallbackMode,
                            swarm_redundancy_level: (SwarmRedundancyLevel?)redundancyLevel,
                            swarm_chunk_retrieval_timeout: chunkRetrievalTimeout,
                            swarm_lookahead_buffer_size: lookaheadBufferSize,
                            swarm_act_timestamp: actTimestamp,
                            swarm_act_publisher: actPublisher,
                            swarm_act_history_address: actHistoryAddress,
                            cancellationToken: ct),
                        cancellationToken).ConfigureAwait(false)).Stream;
                case SwarmClients.Beehive:
                    return (await RunBoundedAsync(
                        Timeouts.ChunkRetrieval,
                        ct => beehiveGeneratedClient.BytesGetAsync(
                            reference: reference.ToString(),
                            swarm_Redundancy_Level: (Clients.Beehive.RedundancyLevel?)redundancyLevel,
                            swarm_Redundancy_Strategy: (Clients.Beehive.RedundancyStrategy?)redundancyStrategy,
                            swarm_Redundancy_Fallback_Mode: redundancyFallbackMode,
                            cancellationToken: ct),
                        cancellationToken).ConfigureAwait(false)).Stream;
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<SwarmResponseHeaders> GetBytesHeadersAsync(
            SwarmReference reference,
            long? actTimestamp = null,
            string? actPublisher = null,
            string? actHistoryAddress = null,
            bool? cache = null,
            RedundancyLevel? redundancyLevel = null,
            RedundancyStrategy? redundancyStrategy = null,
            bool? redundancyFallbackMode = null,
            string? chunkRetrievalTimeout = null,
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.ChunkRetrieval,
                        ct => beeGeneratedClient.BytesHeadAsync(
                            address: reference.ToString(),
                            swarm_cache: cache,
                            swarm_redundancy_strategy: (SwarmRedundancyStrategy?)redundancyStrategy,
                            swarm_redundancy_fallback_mode: redundancyFallbackMode,
                            swarm_redundancy_level: (SwarmRedundancyLevel?)redundancyLevel,
                            swarm_chunk_retrieval_timeout: chunkRetrievalTimeout,
                            swarm_act_timestamp: actTimestamp,
                            swarm_act_publisher: actPublisher,
                            swarm_act_history_address: actHistoryAddress,
                            cancellationToken: ct),
                        cancellationToken).ConfigureAwait(false);
                    return new SwarmResponseHeaders(response.Headers);
                }
                case SwarmClients.Beehive:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.ChunkRetrieval,
                        ct => beehiveGeneratedClient.BytesHeadAsync(
                            reference: reference.ToString(),
                            cancellationToken: ct),
                        cancellationToken).ConfigureAwait(false);
                    return new SwarmResponseHeaders(response.Headers);
                }
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<BlockedPeer[]> GetBlocklistedPeerAddressesAsync(CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    return (await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.BlocklistAsync(ct),
                        cancellationToken).ConfigureAwait(false))
                        .Peers.Select(i => new BlockedPeer(
                            Address: i.Address,
                            FullNode: i.FullNode,
                            Reason: i.Reason,
                            Duration: i.Duration)).ToArray();
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<ChainState> GetChainStateAsync(CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.ChainRead,
                        ct => beeGeneratedClient.ChainstateAsync(ct),
                        cancellationToken).ConfigureAwait(false);
                    return new ChainState(
                        Block: response.Block,
                        ChainTip: response.ChainTip,
                        CurrentPrice: ReadChainPrice(response.CurrentPrice),
                        TotalAmount: BzzValue.FromPlurString(response.TotalAmount),
                        MinimumValidityBlocks: response.MinimumValidityBlocks);
                }
                case SwarmClients.Beehive:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.ChainRead,
                        ct => beehiveGeneratedClient.ChainstateAsync(ct),
                        cancellationToken).ConfigureAwait(false);
                    return new ChainState(
                        Block: response.Block,
                        ChainTip: response.ChainTip,
                        CurrentPrice: ReadChainPrice(response.CurrentPrice),
                        TotalAmount: BzzValue.FromPlurString(response.TotalAmount),
                        MinimumValidityBlocks: 0);
                }
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<EthAddress> GetChequebookAddressAsync(CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    return (await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.ChequebookAddressAsync(ct),
                        cancellationToken).ConfigureAwait(false))
                        .ChequebookAddress1;
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<ChequebookBalance> GetChequebookBalanceAsync(CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.ChainRead,
                        ct => beeGeneratedClient.ChequebookBalanceAsync(ct),
                        cancellationToken).ConfigureAwait(false);
                    return new ChequebookBalance(
                        totalBalance: BzzValue.FromPlurString(response.TotalBalance),
                        availableBalance: BzzValue.FromPlurString(response.AvailableBalance));
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<ChequebookCashout> GetChequebookCashoutForPeerAsync(
            string peerAddress,
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.ChainRead,
                        ct => beeGeneratedClient.ChequebookCashoutGetAsync(
                            peerAddress,
                            ct),
                        cancellationToken).ConfigureAwait(false);
                    return new ChequebookCashout(
                        peer: response.Peer,
                        lastCashedCheque: response.LastCashedCheque is not null
                            ? new ChequePayment(
                                response.LastCashedCheque.Beneficiary,
                                response.LastCashedCheque.Chequebook,
                                BzzValue.FromPlurString(response.LastCashedCheque.Payout))
                            : null,
                        transactionHash: response.TransactionHash,
                        result: response.Result is not null
                            ? new ResultChequebook(
                                recipient: response.Result.Recipient,
                                lastPayout: BzzValue.FromPlurString(response.Result.LastPayout),
                                bounced: response.Result.Bounced)
                            : null,
                        uncashedAmount: BzzValue.FromPlurString(response.UncashedAmount));
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<ChequebookCheque> GetChequebookChequeForPeerAsync(
            string peerId,
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.ChequebookChequeGetAsync(peerId, ct),
                        cancellationToken).ConfigureAwait(false);
                    return new ChequebookCheque(
                        peer: response.Peer,
                        lastReceived: response.Lastreceived is not null ? new ChequePayment(
                            beneficiary: response.Lastreceived.Beneficiary,
                            chequebook: response.Lastreceived.Chequebook,
                            payout: BzzValue.FromPlurString(response.Lastreceived.Payout)) : null,
                        lastSent: response.Lastsent is not null ? new ChequePayment(
                            beneficiary: response.Lastsent.Beneficiary,
                            chequebook: response.Lastsent.Chequebook,
                            payout: BzzValue.FromPlurString(response.Lastsent.Payout)) : null);
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<SwarmChunk> GetChunkAsync(
            SwarmHash hash,
            SwarmChunkBmt swarmChunkBmt,
            bool? cache = null,
            long? actTimestamp = null,
            string? actPublisher = null,
            string? actHistoryAddress = null,
            CancellationToken cancellationToken = default)
        {
            using var memoryStream = new MemoryStream();
            var stream = await GetChunkStreamAsync(
                hash,
                cache,
                actTimestamp,
                actPublisher,
                actHistoryAddress,
                cancellationToken).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                await stream.CopyToAsync(memoryStream, cancellationToken).ConfigureAwait(false);
            }
            var chunkData = memoryStream.ToArray();

            return SwarmChunk.BuildChunkFromHashAndData(hash, chunkData, swarmChunkBmt);
        }

        public async Task<Stream> GetChunkStreamAsync(
            SwarmHash hash,
            bool? cache = null,
            long? actTimestamp = null,
            string? actPublisher = null,
            string? actHistoryAddress = null,
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    return (await RunBoundedAsync(
                        Timeouts.ChunkRetrieval,
                        ct => beeGeneratedClient.ChunksGetAsync(
                            hash.ToString(),
                            cache,
                            actTimestamp,
                            actPublisher,
                            actHistoryAddress,
                            ct),
                        cancellationToken).ConfigureAwait(false)).Stream;
                case SwarmClients.Beehive:
                    return (await RunBoundedAsync(
                        Timeouts.ChunkRetrieval,
                        ct => beehiveGeneratedClient.ChunksGetAsync(
                            hash.ToString(),
                            ct),
                        cancellationToken).ConfigureAwait(false)).Stream;
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task GetChunksStreamWebSocketAsync(
            ulong? tagHeader = null,
            ulong? tagQuery = null,
            PostageBatchId? batchId = null,
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.ChunksStreamAsync(
                            swarm_tagHeader: tagHeader,
                            swarm_tagQuery: tagQuery,
                            swarm_postage_batch_id: batchId?.ToString(),
                            cancellationToken: ct),
                        cancellationToken).ConfigureAwait(false);
                    return;
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope")]
        public async Task<IChunkWebSocketUploader> GetChunkUploaderWebSocketAsync(
            PostageBatchId batchId,
            TagId? tagId = null,
            CancellationToken cancellationToken = default)
        {
            // Build uploader.
            var webSocket = await OpenChunkUploadWebSocketConnectionAsync(
                "chunks/stream",
                batchId,
                tagId,
                ChunkStreamWSInternalBufferSize,
                ChunkStreamWSReceiveBufferSize,
                ChunkStreamWSSendBufferSize,
                cancellationToken).ConfigureAwait(false);
            return new ChunkWebSocketUploader(webSocket);
        }

        public async Task<PeerBalance> GetConsumedBalanceWithPeerAsync(
            string peerAddress,
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    var response = await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.ConsumedGetAsync(peerAddress, ct),
                        cancellationToken).ConfigureAwait(false);
                    return new PeerBalance(
                        Peer: response.Peer,
                        Balance: BzzValue.FromPlurString(response.Balance1),
                        ThresholdReceived: BzzValue.FromPlurString(response.Thresholdreceived),
                        ThresholdGiven: BzzValue.FromPlurString(response.Thresholdgiven));
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<FileResponse> GetFileAsync(
            SwarmAddress address,
            bool? cache = null,
            RedundancyLevel? redundancyLevel = null,
            RedundancyStrategy? redundancyStrategy = null,
            bool? redundancyFallbackMode = null,
            string? chunkRetrievalTimeout = null,
            int? lookaheadBufferSize = null,
            long? actTimestamp = null,
            string? actPublisher = null,
            string? actHistoryAddress = null,
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    if (!address.HasPath)
                    {
                        var response = await RunBoundedAsync(
                            Timeouts.ChunkRetrieval,
                            ct => beeGeneratedClient.BzzGetAsync(
                                address: address.Reference.ToString(),
                                swarm_cache: cache,
                                swarm_redundancy_strategy: (SwarmRedundancyStrategy?)redundancyStrategy,
                                swarm_redundancy_fallback_mode: redundancyFallbackMode,
                                swarm_redundancy_level: (SwarmRedundancyLevel?)redundancyLevel,
                                swarm_chunk_retrieval_timeout: chunkRetrievalTimeout,
                                swarm_lookahead_buffer_size: lookaheadBufferSize,
                                swarm_act_timestamp: actTimestamp,
                                swarm_act_publisher: actPublisher,
                                swarm_act_history_address: actHistoryAddress,
                                cancellationToken: ct),
                            cancellationToken).ConfigureAwait(false);
                        return new FileResponse(
                            new SwarmResponseHeaders(response.Headers),
                            response.Stream);
                    }
                    else
                    {
                        var response = await RunBoundedAsync(
                            Timeouts.ChunkRetrieval,
                            ct => beeGeneratedClient.BzzGetAsync(
                                address: address.Reference.ToString(),
                                path: address.Path,
                                swarm_redundancy_strategy: (SwarmRedundancyStrategy?)redundancyStrategy,
                                swarm_redundancy_fallback_mode: redundancyFallbackMode,
                                swarm_redundancy_level: (SwarmRedundancyLevel?)redundancyLevel,
                                swarm_chunk_retrieval_timeout: chunkRetrievalTimeout,
                                swarm_cache: cache,
                                swarm_lookahead_buffer_size: lookaheadBufferSize,
                                cancellationToken: ct),
                            cancellationToken).ConfigureAwait(false);
                        return new FileResponse(
                            new SwarmResponseHeaders(response.Headers),
                            response.Stream);
                    }
                }
                case SwarmClients.Beehive:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.ChunkRetrieval,
                        ct => beehiveGeneratedClient.BzzGetAsync(
                            address: address.ToString(),
                            swarm_Redundancy_Level: (Clients.Beehive.RedundancyLevel?)redundancyLevel,
                            swarm_Redundancy_Strategy: (Clients.Beehive.RedundancyStrategy?)redundancyStrategy,
                            swarm_Redundancy_Fallback_Mode: redundancyFallbackMode,
                            cancellationToken: ct),
                        cancellationToken).ConfigureAwait(false);
                    return new FileResponse(
                        new SwarmResponseHeaders(response.Headers),
                        response.Stream);
                }
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<(PostageBatch PostageBatch, EthAddress Owner)[]> GetGlobalValidPostageBatchesAsync(
            PostageBatchId? batchId = null,
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    if (batchId.HasValue)
                    {
                        var response = await RunBoundedAsync(
                            Timeouts.Listing,
                            ct => beeGeneratedClient.BatchesGetAsync(
                                batch_id: batchId.Value.ToString(),
                                ct),
                            cancellationToken).ConfigureAwait(false);
                        return [(
                            new PostageBatch(
                                id: response.BatchID,
                                amount: BzzValue.FromPlurString(response.Value),
                                blockNumber: response.Start,
                                depth: response.Depth,
                                exists: true,
                                isImmutable: response.Immutable,
                                isUsable: true,
                                label: null,
                                ttl: TimeSpan.FromSeconds(Math.Min(response.BatchTTL, TimeSpanMaxSeconds)),
                                utilization: 0),
                            EthAddress.FromString(response.Owner))];
                    }
                    else
                    {
                        var response = await RunBoundedAsync(
                            Timeouts.Listing,
                            ct => beeGeneratedClient.BatchesGetAsync(ct),
                            cancellationToken).ConfigureAwait(false);
                        return response.Batches.Select(batch => (
                                new PostageBatch(
                                    id: batch.BatchID,
                                    amount: BzzValue.FromPlurString(batch.Value),
                                    blockNumber: batch.Start,
                                    depth: batch.Depth,
                                    exists: true,
                                    isImmutable: batch.Immutable,
                                    isUsable: true,
                                    label: null,
                                    ttl: TimeSpan.FromSeconds(Math.Min(batch.BatchTTL, TimeSpanMaxSeconds)),
                                    utilization: 0),
                                EthAddress.FromString(batch.Owner)))
                            .ToArray();
                    }
                }
                case SwarmClients.Beehive:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Listing,
                        ct => beehiveGeneratedClient.BatchesAsync(ct),
                        cancellationToken).ConfigureAwait(false);
                    return (response.Batches ?? []).Select(batch => (
                            new PostageBatch(
                                id: batch.BatchID,
                                amount: BzzValue.FromPlurString(batch.Value),
                                blockNumber: batch.Start,
                                depth: batch.Depth,
                                exists: true,
                                isImmutable: batch.Immutable,
                                isUsable: true,
                                label: null,
                                ttl: TimeSpan.FromSeconds(Math.Min(batch.BatchTTL, TimeSpanMaxSeconds)),
                                utilization: 0),
                            batch.Owner == null ? EthAddress.Zero : EthAddress.FromString(batch.Owner)))
                        .ToArray();
                }
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<Health> GetHealthAsync(CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.HealthAsync(ct),
                        cancellationToken).ConfigureAwait(false);
                    return new(
                        isStatusOk: response.Status switch
                        {
                            HealthStatusStatus.Ok => true,
                            HealthStatusStatus.Nok => false,
                            _ => throw new InvalidOperationException()
                        },
                        version: response.Version,
                        apiVersion: response.ApiVersion);
                }
                case SwarmClients.Beehive:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beehiveGeneratedClient.HealthAsync(ct),
                        cancellationToken).ConfigureAwait(false);
                    return new(
                        isStatusOk: response.Status switch
                        {
                            "ok" => true,
                            "nok" => false,
                            _ => throw new InvalidOperationException()
                        },
                        version: response.Version,
                        apiVersion: response.ApiVersion);
                }
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<NeighborhoodStatus[]> GetNeighborhoodsStatus(
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Listing,
                        ct => beeGeneratedClient.StatusNeighborhoodsAsync(ct),
                        cancellationToken).ConfigureAwait(false);
                    return response.Neighborhoods.Select(s => new NeighborhoodStatus(
                        s.Neighborhood,
                        s.Proximity,
                        s.ReserveSizeWithinRadius)).ToArray();
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<SwarmNodeAddresses> GetNodeAddressesAsync(CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.AddressesAsync(ct),
                        cancellationToken).ConfigureAwait(false);
                    return new SwarmNodeAddresses(
                        underlay: response.Underlay.Where(i => !string.IsNullOrWhiteSpace(i)),
                        overlay: response.Overlay,
                        ethereum: response.Ethereum,
                        chainAddress: response.Chain_address,
                        publicKey: response.PublicKey,
                        pssPublicKey: response.PssPublicKey);
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<NodeInfo> GetNodeInfoAsync(CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.NodeAsync(ct),
                        cancellationToken).ConfigureAwait(false);
                    return new(
                        beeMode: response.BeeMode switch
                        {
                            NodeBeeMode.Full => InfoBeeMode.Full,
                            NodeBeeMode.Light => InfoBeeMode.Light,
                            _ => throw new InvalidOperationException()
                        },
                        chequebookEnabled: response.ChequebookEnabled,
                        swapEnabled: response.SwapEnabled);
                }
                case SwarmClients.Beehive:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beehiveGeneratedClient.NodeAsync(ct),
                        cancellationToken).ConfigureAwait(false);
                    return new(
                        beeMode: response.BeeMode switch
                        {
                            "dev" => InfoBeeMode.Dev,
                            "full" => InfoBeeMode.Full,
                            "light" => InfoBeeMode.Light,
                            _ => throw new InvalidOperationException()
                        },
                        chequebookEnabled: response.ChequebookEnabled,
                        swapEnabled: response.SwapEnabled);
                }
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<PostageBatchResponse[]> GetOwnedPostageBatchesAsync(
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Listing,
                        ct => beeGeneratedClient.StampsGetAsync(ct),
                        cancellationToken).ConfigureAwait(false);
                    return response.Stamps.Select(b => new PostageBatchResponse(
                            new PostageBatch(
                                amount: b.Amount != null ? BzzValue.FromPlurString(b.Amount) : null,
                                depth: b.Depth,
                                blockNumber: b.BlockNumber,
                                exists: b.Exists,
                                id: b.BatchID,
                                isImmutable: b.ImmutableFlag,
                                label: b.Label,
                                ttl: TimeSpan.FromSeconds(Math.Min(b.BatchTTL, TimeSpanMaxSeconds)),
                                isUsable: b.Usable,
                                utilization: (uint)b.Utilization),
                            null))
                        .ToArray();
                }
                case SwarmClients.Beehive:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Listing,
                        ct => beehiveGeneratedClient.StampsGetAsync(ct),
                        cancellationToken).ConfigureAwait(false);
                    return (response.Stamps ?? []).Select(b => new PostageBatchResponse(
                            new PostageBatch(
                                amount: b.Amount != null ? BzzValue.FromPlurString(b.Amount) : null,
                                depth: b.Depth,
                                blockNumber: b.BlockNumber ?? 0, //unknown when the error is set
                                exists: b.Exists ?? false, //unknown when the error is set
                                id: b.BatchID,
                                isImmutable: b.ImmutableFlag,
                                label: b.Label,
                                ttl: TimeSpan.FromSeconds(Math.Min(b.BatchTTL, TimeSpanMaxSeconds)),
                                isUsable: b.Usable,
                                utilization: b.Utilization),
                            b.Error))
                        .ToArray();
                }
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<GnosisChainTx[]> GetPendingTransactionsAsync(
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.TransactionsGetAsync(ct),
                        cancellationToken).ConfigureAwait(false);
                    return response.PendingTransactions.Select(tx => new GnosisChainTx(
                            transactionHash: tx.TransactionHash,
                            to: tx.To,
                            nonce: tx.Nonce,
                            gasPrice: XDaiValue.FromWeiString(tx.GasPrice),
                            gasLimit: tx.GasLimit,
                            data: tx.Data,
                            created: tx.Created,
                            description: tx.Description,
                            value: XDaiValue.FromWeiString(tx.Value)))
                        .ToArray();
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<PinStatus> GetPinStatusAsync(
            SwarmReference reference,
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    try
                    {
                        var beePinStatus = await RunBoundedAsync(
                            Timeouts.Local,
                            ct => beeGeneratedClient.PinsGetAsync(reference.ToString(), ct),
                            cancellationToken).ConfigureAwait(false);
                        return new PinStatus(
                            reference,
                            creationTime: null,
                            missingChunks: [],
                            processed: beePinStatus.Reference == reference ? true : null,
                            succeeded: beePinStatus.Reference == reference,
                            pinnedChunks: null);
                    }
                    catch (SwarmSdkApiException e) when (e.StatusCode == 404)
                    {
                        return new PinStatus(
                            reference,
                            creationTime: null,
                            missingChunks: null,
                            processed: null,
                            succeeded: false,
                            pinnedChunks: null);
                    }
                }
                case SwarmClients.Beehive:
                {
                    try
                    {
                        var beehivePinStatus = await RunBoundedAsync(
                            Timeouts.Local,
                            ct => beehiveGeneratedClient.Ev1PinsGetAsync(reference.ToString(), ct),
                            cancellationToken).ConfigureAwait(false);
                        return new PinStatus(
                            reference,
                            creationTime: DateTimeOffset.FromUnixTimeSeconds(beehivePinStatus.CreationTime),
                            missingChunks: beehivePinStatus.MissingChunks.Select(SwarmHash.FromString),
                            processed: beehivePinStatus.Processed,
                            succeeded: beehivePinStatus.Succeeded,
                            pinnedChunks: beehivePinStatus.PinnedChunks);
                    }
                    catch (SwarmSdkApiException e) when (e.StatusCode == 404)
                    {
                        return new PinStatus(
                            reference,
                            creationTime: null,
                            missingChunks: null,
                            processed: null,
                            succeeded: false,
                            pinnedChunks: null);
                    }
                }
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<PostageBatchResponse> GetPostageBatchAsync(
            PostageBatchId batchId,
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    Clients.Bee.PostageBatch response;
                    try
                    {
                        response = await RunBoundedAsync(
                            Timeouts.Local,
                            ct => beeGeneratedClient.StampsGetAsync(
                                batchId.ToString(),
                                ct),
                            cancellationToken).ConfigureAwait(false);
                    }
                    catch (SwarmSdkApiException<ProblemDetails> e) when (
                        e.StatusCode == 400 && e.Result.Message == BatchNotUsableMessage)
                    {
                        return BuildNotUsableBatchResponse(batchId);
                    }
                    return new PostageBatchResponse(
                        new PostageBatch(
                            amount: response.Amount != null ? BzzValue.FromPlurString(response.Amount) : null,
                            depth: response.Depth,
                            blockNumber: response.BlockNumber,
                            exists: response.Exists,
                            id: response.BatchID,
                            isImmutable: response.ImmutableFlag,
                            label: response.Label,
                            ttl: TimeSpan.FromSeconds(Math.Min(response.BatchTTL, TimeSpanMaxSeconds)),
                            isUsable: response.Usable,
                            utilization: (uint)response.Utilization),
                        null);
                }
                case SwarmClients.Beehive:
                {
                    PostageBatchDto response;
                    try
                    {
                        response = await RunBoundedAsync(
                            Timeouts.Local,
                            ct => beehiveGeneratedClient.StampsGetAsync(
                                batchId.ToString(),
                                ct),
                            cancellationToken).ConfigureAwait(false);
                    }
                    catch (SwarmSdkApiException<BeeErrorDto> e) when (
                        e.StatusCode == 400 && e.Result.Message == BatchNotUsableMessage)
                    {
                        return BuildNotUsableBatchResponse(batchId);
                    }
                    return new PostageBatchResponse(
                        new PostageBatch(
                            amount: response.Amount != null ? BzzValue.FromPlurString(response.Amount) : null,
                            depth: response.Depth,
                            blockNumber: response.BlockNumber ?? 0, //unknown when the error is set
                            exists: response.Exists ?? false, //unknown when the error is set
                            id: response.BatchID,
                            isImmutable: response.ImmutableFlag,
                            label: response.Label,
                            ttl: TimeSpan.FromSeconds(Math.Min(response.BatchTTL, TimeSpanMaxSeconds)),
                            isUsable: response.Usable,
                            utilization: response.Utilization),
                        response.Error);
                }
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<PostageBucketsStatus> GetPostageBatchBucketsAsync(
            PostageBatchId batchId,
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.StampsBucketsAsync(
                            batchId.ToString(),
                            ct),
                        cancellationToken).ConfigureAwait(false);
                    return new(
                        bucketDepth: response.BucketDepth,
                        bucketUpperBound: (uint)response.BucketUpperBound,
                        collisions: response.Buckets.Select(b => (uint)b.Collisions),
                        depth: response.Depth);
                }
                case SwarmClients.Beehive:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beehiveGeneratedClient.StampsBucketsAsync(
                            batchId.ToString(),
                            ct),
                        cancellationToken).ConfigureAwait(false);
                    return new(
                        bucketDepth: response.BucketDepth,
                        bucketUpperBound: (uint)response.BucketUpperBound,
                        collisions: response.Buckets.Select(b => (uint)b.Collisions),
                        depth: response.Depth);
                }
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<bool> GetReadinessAsync(CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    try
                    {
                        await RunBoundedAsync(
                            Timeouts.Local,
                            ct => beeGeneratedClient.ReadinessAsync(ct),
                            cancellationToken).ConfigureAwait(false);
                        return true;
                    }
                    catch (SwarmSdkApiException e) when (e.StatusCode == 400)
                    {
                        return false;
                    }
                }
                case SwarmClients.Beehive:
                {
                    try
                    {
                        await RunBoundedAsync(
                            Timeouts.Local,
                            ct => beehiveGeneratedClient.ReadinessAsync(ct),
                            cancellationToken).ConfigureAwait(false);
                        return true;
                    }
                    catch (SwarmSdkApiException e) when (e.StatusCode == 400)
                    {
                        return false;
                    }
                }
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<ReserveCommitment> GetReserveCommitmentAsync(int depth, string anchor1, string anchor2,
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.ContentTransfer,
                        ct => beeGeneratedClient.RchashAsync(depth, anchor1, anchor2, ct),
                        cancellationToken).ConfigureAwait(false);
                    return new(
                        duration: TimeSpan.FromSeconds(Math.Min(response.DurationSeconds, TimeSpanMaxSeconds)),
                        hash: response.Hash,
                        proof1: new ReserveCommitmentProof(
                            chunkSpan: response.Proofs.Proof1.ChunkSpan,
                            postageProof: new PostageProof(
                                index: response.Proofs.Proof1.PostageProof.Index,
                                postageId: response.Proofs.Proof1.PostageProof.PostageId,
                                signature: response.Proofs.Proof1.PostageProof.Signature,
                                timeStamp: DateTimeOffset.FromUnixTimeSeconds(
                                    long.Parse(response.Proofs.Proof1.PostageProof.TimeStamp,
                                        CultureInfo.InvariantCulture))),
                            proofSegments: response.Proofs.Proof1.ProofSegments ?? Array.Empty<string>(),
                            proofSegments2: response.Proofs.Proof1.ProofSegments2 ?? Array.Empty<string>(),
                            proofSegments3: response.Proofs.Proof1.ProofSegments3 ?? Array.Empty<string>(),
                            proveSegment: response.Proofs.Proof1.ProveSegment,
                            proveSegment2: response.Proofs.Proof1.ProveSegment2,
                            socProof: (response.Proofs.Proof1.SocProof ?? Array.Empty<ApiSOCProof>())
                            .Select(p => new SocProof(
                                chunkHash: p.ChunkAddr,
                                identifier: p.Identifier,
                                signature: p.Signature,
                                signer: p.Signer))),
                        proof2: new ReserveCommitmentProof(
                            chunkSpan: response.Proofs.Proof2.ChunkSpan,
                            postageProof: new PostageProof(
                                index: response.Proofs.Proof2.PostageProof.Index,
                                postageId: response.Proofs.Proof2.PostageProof.PostageId,
                                signature: response.Proofs.Proof2.PostageProof.Signature,
                                timeStamp: DateTimeOffset.FromUnixTimeSeconds(
                                    long.Parse(response.Proofs.Proof2.PostageProof.TimeStamp,
                                        CultureInfo.InvariantCulture))),
                            proofSegments: response.Proofs.Proof2.ProofSegments ?? Array.Empty<string>(),
                            proofSegments2: response.Proofs.Proof2.ProofSegments2 ?? Array.Empty<string>(),
                            proofSegments3: response.Proofs.Proof2.ProofSegments3 ?? Array.Empty<string>(),
                            proveSegment: response.Proofs.Proof2.ProveSegment,
                            proveSegment2: response.Proofs.Proof2.ProveSegment2,
                            socProof: (response.Proofs.Proof2.SocProof ?? Array.Empty<ApiSOCProof>())
                            .Select(p => new SocProof(
                                chunkHash: p.ChunkAddr,
                                identifier: p.Identifier,
                                signature: p.Signature,
                                signer: p.Signer))),
                        proofLast: new ReserveCommitmentProof(
                            chunkSpan: response.Proofs.ProofLast.ChunkSpan,
                            postageProof: new PostageProof(
                                index: response.Proofs.ProofLast.PostageProof.Index,
                                postageId: response.Proofs.ProofLast.PostageProof.PostageId,
                                signature: response.Proofs.ProofLast.PostageProof.Signature,
                                timeStamp: DateTimeOffset.FromUnixTimeSeconds(
                                    long.Parse(response.Proofs.ProofLast.PostageProof.TimeStamp,
                                        CultureInfo.InvariantCulture))),
                            proofSegments: response.Proofs.ProofLast.ProofSegments ?? Array.Empty<string>(),
                            proofSegments2: response.Proofs.ProofLast.ProofSegments2 ?? Array.Empty<string>(),
                            proofSegments3: response.Proofs.ProofLast.ProofSegments3 ?? Array.Empty<string>(),
                            proveSegment: response.Proofs.ProofLast.ProveSegment,
                            proveSegment2: response.Proofs.ProofLast.ProveSegment2,
                            socProof: (response.Proofs.ProofLast.SocProof ?? Array.Empty<ApiSOCProof>())
                            .Select(p => new SocProof(
                                chunkHash: p.ChunkAddr,
                                identifier: p.Identifier,
                                signature: p.Signature,
                                signer: p.Signer))));
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<ReserveState> GetReserveStateAsync(CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.ReservestateAsync(ct),
                        cancellationToken).ConfigureAwait(false);
                    return new(
                        commitment: response.Commitment,
                        radius: response.Radius,
                        reserveCapacityDoubling: response.ReserveCapacityDoubling,
                        storageRadius: response.StorageRadius);
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<SettlementData> GetSettlementsWithPeerAsync(
            string peerAddress,
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.SettlementsGetAsync(peerAddress, ct),
                        cancellationToken).ConfigureAwait(false);
                    return new SettlementData(
                        peer: response.Peer,
                        received: BzzValue.FromPlurString(response.Received),
                        sent: BzzValue.FromPlurString(response.Sent));
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<SwarmSoc> GetSocAsync(
            EthAddress owner,
            SwarmSocIdentifier identifier,
            bool? cache = null,
            long? actTimestamp = null,
            string? actPublisher = null,
            string? actHistoryAddress = null,
            CancellationToken cancellationToken = default)
        {
            // The SOC address is the keccak256 of identifier and owner: download the chunk at that address.
            var swarmChunkBmt = new SwarmChunkBmt();
            var address = SwarmSoc.BuildHash(identifier, owner, swarmChunkBmt.Hasher);

            var chunk = await GetChunkAsync(
                address,
                swarmChunkBmt,
                cache,
                actTimestamp,
                actPublisher,
                actHistoryAddress,
                cancellationToken).ConfigureAwait(false);

            if (chunk is not SwarmSoc soc ||
                soc.Owner != owner ||
                soc.Identifier != identifier)
                throw new SwarmChunkVerificationException(
                    address,
                    $"Downloaded chunk at {address} is not the expected single owner chunk");

            return soc;
        }

        public async Task<FileResponse> GetSocDataAsync(
            EthAddress owner,
            string id,
            bool? onlyRootChunk = null,
            bool? cache = null,
            RedundancyStrategy? redundancyStrategy = null,
            bool? redundancyFallbackMode = null,
            string? chunkRetrievalTimeout = null,
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.ChunkRetrieval,
                        ct => beeGeneratedClient.SocGetAsync(
                            owner: owner.ToString(),
                            id: id,
                            swarm_only_root_chunk: onlyRootChunk,
                            swarm_cache: cache,
                            swarm_redundancy_strategy: (SwarmRedundancyStrategy?)redundancyStrategy,
                            swarm_redundancy_fallback_mode: redundancyFallbackMode,
                            swarm_chunk_retrieval_timeout: chunkRetrievalTimeout,
                            cancellationToken: ct),
                        cancellationToken).ConfigureAwait(false);
                    return new FileResponse(
                        new SwarmResponseHeaders(response.Headers),
                        response.Stream);
                }
                case SwarmClients.Beehive:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.ChunkRetrieval,
                        ct => beehiveGeneratedClient.SocGetAsync(
                            owner: owner.ToString(),
                            id: id,
                            swarm_Only_Root_Chunk: onlyRootChunk,
                            swarm_Redundancy_Strategy: (Clients.Beehive.RedundancyStrategy?)redundancyStrategy,
                            swarm_Redundancy_Fallback_Mode: redundancyFallbackMode,
                            cancellationToken: ct),
                        cancellationToken).ConfigureAwait(false);
                    return new FileResponse(
                        new SwarmResponseHeaders(response.Headers),
                        response.Stream);
                }
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<Topology> GetSwarmTopologyAsync(CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.TopologyAsync(ct),
                        cancellationToken).ConfigureAwait(false);
                    return new(
                        baseAddr: response.BaseAddr,
                        bins: response.Bins.ToDictionary(
                            i => i.Key,
                            i => new PeersAggregate(
                                population: i.Value.Population,
                                connected: i.Value.Connected,
                                disconnectedPeers: i.Value.DisconnectedPeers.Select(peer => new Peer(
                                    address: peer.Address,
                                    lastSeenTimestamp: peer.Metrics.LastSeenTimestamp,
                                    sessionConnectionRetry: peer.Metrics.SessionConnectionRetry,
                                    connectionTotalDuration: peer.Metrics.ConnectionTotalDuration,
                                    sessionConnectionDuration: peer.Metrics.SessionConnectionDuration,
                                    sessionConnectionDirection: peer.Metrics.SessionConnectionDirection,
                                    latencyEwma: peer.Metrics.LatencyEWMA)),
                                connectedPeers: i.Value.ConnectedPeers.Select(peer => new Peer(
                                    address: peer.Address,
                                    lastSeenTimestamp: peer.Metrics.LastSeenTimestamp,
                                    sessionConnectionRetry: peer.Metrics.SessionConnectionRetry,
                                    connectionTotalDuration: peer.Metrics.ConnectionTotalDuration,
                                    sessionConnectionDuration: peer.Metrics.SessionConnectionDuration,
                                    sessionConnectionDirection: peer.Metrics.SessionConnectionDirection,
                                    latencyEwma: peer.Metrics.LatencyEWMA)))),
                        connected: response.Connected,
                        depth: response.Depth,
                        networkAvailability: response.NetworkAvailability switch
                        {
                            BzzTopologyNetworkAvailability.Unknown => NetworkAvailability.Unknown,
                            BzzTopologyNetworkAvailability.Available => NetworkAvailability.Available,
                            BzzTopologyNetworkAvailability.Unavailable => NetworkAvailability.Unavailable,
                            _ => throw new InvalidOperationException(),
                        },
                        nnLowWatermark: response.NnLowWatermark,
                        population: response.Population,
                        reachability: response.Reachability switch
                        {
                            BzzTopologyReachability.Unknown => Reachability.Unknown,
                            BzzTopologyReachability.Public => Reachability.Public,
                            BzzTopologyReachability.Private => Reachability.Private,
                            _ => throw new InvalidOperationException(),
                        },
                        timestamp: DateTimeOffset.FromUnixTimeSeconds(
                            long.Parse(response.Timestamp, CultureInfo.InvariantCulture)));
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<TagInfo> GetTagInfoAsync(
            TagId id,
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.TagsGetAsync(id.Value, ct),
                        cancellationToken).ConfigureAwait(false);
                    return new TagInfo(
                        Id: new TagId(response.Uid),
                        Address: response.Address,
                        StartedAt: response.StartedAt,
                        Split: response.Split,
                        Seen: response.Seen,
                        Stored: response.Stored,
                        Sent: response.Sent,
                        Synced: response.Synced);
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<TagInfo[]> GetTagsListAsync(
            int? offset = null,
            int? limit = null,
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var tags =
                        (await RunBoundedAsync(
                            Timeouts.Local,
                            ct => beeGeneratedClient.TagsGetAsync(offset, limit, ct),
                            cancellationToken).ConfigureAwait(false)).Tags ??
                        Array.Empty<NewTagResponse>();
                    return tags.Select(t => new TagInfo(
                            Id: new TagId(t.Uid),
                            Address: t.Address,
                            StartedAt: t.StartedAt,
                            Split: t.Split,
                            Seen: t.Seen,
                            Stored: t.Stored,
                            Sent: t.Sent,
                            Synced: t.Synced))
                        .ToArray();
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<GnosisChainTx> GetTransactionInfoAsync(
            EthTxHash txHash,
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.TransactionsGetAsync(txHash.ToString(), ct),
                        cancellationToken).ConfigureAwait(false);
                    return new GnosisChainTx(
                        transactionHash: response.TransactionHash,
                        to: response.To,
                        nonce: response.Nonce,
                        gasPrice: XDaiValue.FromWeiString(response.GasPrice),
                        gasLimit: response.GasLimit,
                        data: response.Data,
                        created: response.Created,
                        description: response.Description,
                        value: XDaiValue.FromWeiString(response.Value));
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<WalletBalances> GetWalletBalance(CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.ChainRead,
                        ct => beeGeneratedClient.WalletAsync(ct),
                        cancellationToken).ConfigureAwait(false);
                    return new(
                        bzzBalance: BzzValue.FromPlurString(response.BzzBalance),
                        xDaiBalance: XDaiValue.FromWeiString(response.NativeTokenBalance));
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<string> GetWelcomeMessageAsync(CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    return (await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.WelcomeMessageGetAsync(ct),
                        cancellationToken).ConfigureAwait(false))
                        .WelcomeMessage1;
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public Task<ICollection<string>> GranteeGetAsync(
            string reference,
            RedundancyLevel? redundancyLevel = null,
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    return RunBoundedAsync(
                        Timeouts.ChunkRetrieval,
                        ct => beeGeneratedClient.GranteeGetAsync(
                            address: reference,
                            swarm_redundancy_level: (SwarmRedundancyLevel?)redundancyLevel,
                            cancellationToken: ct),
                        cancellationToken);
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<GranteeResponse> GranteePatchAsync(
            string reference,
            string actHistoryAddress,
            PostageBatchId batchId,
            string[] addList,
            string[] revokeList,
            TagId? tagId = null,
            bool? pin = null,
            bool? deferredUpload = null,
            RedundancyLevel redundancyLevel = RedundancyLevel.None,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return new GranteeResponse(SwarmHash.Zero.ToString(), "");
            
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.ChunkPush,
                        ct => beeGeneratedClient.GranteePatchAsync(
                            address: reference,
                            swarm_act_history_address: actHistoryAddress,
                            swarm_postage_batch_id: batchId.ToString(),
                            new ActGranteesPatchRequest { Add = addList, Revoke = revokeList },
                            swarm_tag: tagId?.Value,
                            swarm_pin: pin,
                            swarm_deferred_upload: deferredUpload,
                            swarm_redundancy_level: (SwarmRedundancyLevel)redundancyLevel,
                            cancellationToken: ct),
                        cancellationToken).ConfigureAwait(false);
                    return new GranteeResponse(response.Ref, response.Historyref);
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<GranteeResponse> GranteePostAsync(
            PostageBatchId batchId,
            string[] grantees,
            TagId? tagId = null,
            bool? pin = null,
            bool? deferredUpload = null,
            string? actHistoryAddress = null,
            RedundancyLevel redundancyLevel = RedundancyLevel.None,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return new GranteeResponse(SwarmHash.Zero.ToString(), "");

            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.ChunkPush,
                        ct => beeGeneratedClient.GranteePostAsync(
                            swarm_postage_batch_id: batchId.ToString(),
                            new ActGranteesCreateRequest(){ Grantees = grantees },
                            swarm_tag: tagId?.Value,
                            swarm_pin: pin,
                            swarm_deferred_upload: deferredUpload,
                            swarm_act_history_address: actHistoryAddress,
                            swarm_redundancy_level: (SwarmRedundancyLevel)redundancyLevel,
                            cancellationToken: ct),
                        cancellationToken).ConfigureAwait(false);
                    return new GranteeResponse(response.Ref, response.Historyref);
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<bool> IsChunkExistingAsync(
            SwarmHash hash,
            long? actTimestamp = null,
            string? actPublisher = null,
            string? actHistoryAddress = null,
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    try
                    {
                        await RunBoundedAsync(
                            Timeouts.Local,
                            ct => beeGeneratedClient.ChunksHeadAsync(
                                hash.ToString(),
                                actTimestamp,
                                actPublisher,
                                actHistoryAddress,
                                ct),
                            cancellationToken).ConfigureAwait(false);
                        return true;
                    }
                    catch (SwarmSdkApiException e) when (e.StatusCode == 404)
                    {
                        return false;
                    }
                }
                case SwarmClients.Beehive:
                {
                    try
                    {
                        await RunBoundedAsync(
                            Timeouts.Local,
                            ct => beehiveGeneratedClient.ChunksHeadAsync(
                                hash.ToString(),
                                ct),
                            cancellationToken).ConfigureAwait(false);
                        return true;
                    }
                    catch (SwarmSdkApiException e) when (e.StatusCode == 404)
                    {
                        return false;
                    }
                }
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<bool> IsContentRetrievableAsync(
            SwarmReference reference,
            RedundancyLevel? redundancyLevel = null,
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    return (await RunBoundedAsync(
                        Timeouts.ContentTransfer,
                        ct => beeGeneratedClient.StewardshipGetAsync(
                                address: reference.ToString(),
                                swarm_redundancy_level: (SwarmRedundancyLevel?)redundancyLevel,
                                cancellationToken: ct),
                        cancellationToken).ConfigureAwait(false))
                        .IsRetrievable;
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<LogData> LoggersGetAsync(CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.LoggersGetAsync(ct),
                        cancellationToken).ConfigureAwait(false);
                    return new(
                        loggers: response.Loggers.Select(
                            i => new Loggers(
                                id: i.Id,
                                logger: i.Logger1,
                                subsystem: i.Subsystem,
                                verbosity: i.Verbosity)).ToList(),
                        tree: response.Tree.ToDictionary(i => i.Key, i => i.Value?.Plus.ToList() ?? new List<string>()));
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<LogData> LoggersGetAsync(string exp, CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.LoggersGetAsync(exp, ct),
                        cancellationToken).ConfigureAwait(false);
                    return new(
                        loggers: response.Loggers.Select(
                            i => new Loggers(
                                id: i.Id,
                                logger: i.Logger1,
                                subsystem: i.Subsystem,
                                verbosity: i.Verbosity)).ToList(),
                        tree: response.Tree.ToDictionary(i => i.Key, i => i.Value?.Plus.ToList() ?? new List<string>()));
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task LoggersPutAsync(string exp, Verbosity verbosity, CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return;
            
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.LoggersPutAsync(
                            exp,
                            verbosity switch
                            {
                                Verbosity.None => Clients.Bee.Verbosity.None,
                                Verbosity.Error => Clients.Bee.Verbosity.Error,
                                Verbosity.Warning => Clients.Bee.Verbosity.Warning,
                                Verbosity.Info => Clients.Bee.Verbosity.Info,
                                Verbosity.Debug => Clients.Bee.Verbosity.Debug,
                                Verbosity.All => Clients.Bee.Verbosity.All,
                                _ => throw new ArgumentOutOfRangeException(nameof(verbosity), verbosity, null)
                            },
                            ct),
                        cancellationToken).ConfigureAwait(false);
                    break;
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<WebSocket> OpenChunkUploadWebSocketConnectionAsync(
            string endpointPath,
            PostageBatchId batchId,
            TagId? tagId,
            int internalBufferSize,
            int receiveBufferSize,
            int sendBufferSize,
            CancellationToken cancellationToken)
        {
            // Build protocol upgrade request.
            //url
            var urlBuilder = new StringBuilder();
            urlBuilder.Append(NodeUrl);
            urlBuilder.Append(endpointPath);
            var url = urlBuilder.ToString();
            
            //secret key
            byte[] keyBytes = new byte[16];
            RandomNumberGenerator.Fill(keyBytes);
            
            //request
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Add("Connection", "Upgrade");
            request.Headers.Add("Upgrade", "websocket");
            request.Headers.Add("Sec-WebSocket-Version", "13");
            request.Headers.Add("Sec-WebSocket-Key", Convert.ToBase64String(keyBytes));
            request.Headers.Add("swarm-postage-batch-id", batchId.ToString());
            if (tagId.HasValue)
                request.Headers.Add("swarm-tag", tagId.Value.ToString());

            // Send request.
            var response = await RunBoundedAsync(
                Timeouts.Local,
                ct => httpClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    ct),
                cancellationToken).ConfigureAwait(false);

            // Evaluate response and upgrade.
            if (response.StatusCode != HttpStatusCode.SwitchingProtocols)
                throw new InvalidOperationException($"Failed to upgrade to WebSocket: {response.StatusCode}");
            
            // Create websocket from stream.
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var internalBufferArray = new byte[internalBufferSize];
            var webSocket = WebSocket.CreateClientWebSocket(
                stream,
                null,
                receiveBufferSize,
                sendBufferSize,
                WebSocket.DefaultKeepAliveInterval,
                false,
                internalBufferArray);
            return webSocket;
        }

        public async Task<string> RebroadcastTransactionAsync(
            EthTxHash txHash,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return "";

            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    return (await RunBoundedAsync(
                        Timeouts.TransactionSend,
                        ct => beeGeneratedClient.TransactionsPostAsync(txHash.ToString(), ct),
                        cancellationToken)
                        .ConfigureAwait(false)).TransactionHash;
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<RedistributionState> RedistributionStateAsync(CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.RedistributionstateGetAsync(ct),
                        cancellationToken).ConfigureAwait(false);
                    return new(
                        isFrozen: response.IsFrozen,
                        isFullySynced: response.IsFullySynced,
                        isHealthy: response.IsHealthy,
                        enabled: response.Enabled,
                        hasCommittedThisRound: response.HasCommittedThisRound,
                        hasRevealedThisRound: response.HasRevealedThisRound,
                        round: response.Round,
                        lastWonRound: response.LastWonRound,
                        lastPlayedRound: response.LastPlayedRound,
                        lastFrozenRound: response.LastFrozenRound,
                        block: response.Block,
                        reward: BzzValue.FromPlurString(response.Reward),
                        fees: XDaiValue.FromWeiString(response.Fees));
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public Task ReuploadContentAsync(
            SwarmReference reference,
            PostageBatchId batchId,
            RedundancyLevel? redundancyLevel = null,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return Task.CompletedTask;

            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    return RunBoundedAsync(
                        Timeouts.ContentTransfer,
                        ct => beeGeneratedClient.StewardshipPutAsync(
                            address: reference.ToString(),
                            swarm_postage_batch_id: batchId.ToString(),
                            swarm_redundancy_level: (SwarmRedundancyLevel?)redundancyLevel,
                            cancellationToken: ct),
                        cancellationToken);
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public Task SendPssAsync(
            string topic,
            string targets,
            PostageBatchId batchId,
            string? recipient = null,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return Task.CompletedTask;

            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    return RunBoundedAsync(
                        Timeouts.ChunkPush,
                        ct => beeGeneratedClient.PssSendAsync(topic, targets, batchId.ToString(), recipient, ct),
                        cancellationToken);
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<bool> SetRedistributionParticipationAsync(
            bool enabled,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return enabled;

            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    //a flag of the node's agent: no transaction
                    var response = await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.RedistributionstatePatchAsync(
                            new RedistributionEnableRequest { Enabled = enabled },
                            ct),
                        cancellationToken).ConfigureAwait(false);
                    return response.Enabled;
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public Task SetWelcomeMessageAsync(
            string welcomeMessage,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return Task.CompletedTask;

            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    return RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.WelcomeMessagePostAsync(
                            body: new WelcomeMessage { WelcomeMessage1 = welcomeMessage },
                            cancellationToken: ct),
                        cancellationToken);
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task StakeDeleteAsync(
            XDaiValue? gasPrice = null,
            ulong? gasLimit = null,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return;

            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    //bee's staking contract waits for the receipt before answering, unlike the chequebook and wallet ones
                    await RunBoundedAsync(
                        Timeouts.TransactionWait,
                        ct => beeGeneratedClient.StakeDeleteAsync(
                            gasPrice?.ToWeiString(),
                            gasLimit,
                            ct),
                        cancellationToken).ConfigureAwait(false);
                    break;
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<StakeInfo> StakeGetAsync(CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.ChainRead,
                        ct => beeGeneratedClient.StakeGetAsync(ct),
                        cancellationToken).ConfigureAwait(false);
                    return new(
                        stakedAmount: BzzValue.FromPlurString(response.StakedAmount),
                        minimumDeposit: response.MinimumDeposit is null ? null : BzzValue.FromPlurString(response.MinimumDeposit));
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task StakePostAsync(
            BzzValue amount,
            XDaiValue? gasPrice = null,
            ulong? gasLimit = null,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return;

            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    //bee's staking contract waits for the receipt before answering, unlike the chequebook and wallet ones
                    await RunBoundedAsync(
                        Timeouts.TransactionWait,
                        ct => beeGeneratedClient.StakePostAsync(
                            amount.ToPlurString(),
                            gasPrice?.ToWeiString(),
                            gasLimit,
                            ct),
                        cancellationToken).ConfigureAwait(false);
                    break;
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public Task StakeWithdrawableDeleteAsync(
            XDaiValue? gasPrice = null,
            ulong? gasLimit = null,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return Task.CompletedTask;

            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    //bee's staking contract waits for the receipt before answering, unlike the chequebook and wallet ones
                    return RunBoundedAsync(
                        Timeouts.TransactionWait,
                        ct => beeGeneratedClient.StakeWithdrawableDeleteAsync(gasPrice?.ToWeiString(), gasLimit, ct),
                        cancellationToken);
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public Task StakeWithdrawableGetAsync(CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    return RunBoundedAsync(
                        Timeouts.ChainRead,
                        ct => beeGeneratedClient.StakeWithdrawableGetAsync(ct),
                        cancellationToken);
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<StatusNode> StatusNodeAsync(CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.StatusAsync(ct),
                        cancellationToken).ConfigureAwait(false);
                    return new(
                        overlay: response.Overlay,
                        beeMode: response.BeeMode switch
                        {
                            StatusSnapshotResponseBeeMode.Light => StatusBeeMode.Light,
                            StatusSnapshotResponseBeeMode.Full => StatusBeeMode.Full,
                            StatusSnapshotResponseBeeMode.UltraLight => StatusBeeMode.UltraLight,
                            StatusSnapshotResponseBeeMode.Unknown => StatusBeeMode.Unknown,
                            _ => throw new InvalidOperationException()
                        },
                        proximity: response.Proximity,
                        reserveSize: response.ReserveSize,
                        reserveSizeWithinRadius: response.ReserveSizeWithinRadius,
                        pullsyncRate: response.PullsyncRate,
                        storageRadius: response.StorageRadius,
                        connectedPeers: response.ConnectedPeers,
                        neighborhoodSize: response.NeighborhoodSize,
                        requestFailed: response.RequestFailed,
                        batchCommitment: response.BatchCommitment,
                        isReachable: response.IsReachable,
                        lastSyncedBlock: response.LastSyncedBlock,
                        committedDepth: response.CommittedDepth,
                        isWarmingUp: response.IsWarmingUp);
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<StatusNode[]> StatusPeersAsync(CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                {
                    var response = await RunBoundedAsync(
                        Timeouts.Listing,
                        ct => beeGeneratedClient.StatusPeersAsync(ct),
                        cancellationToken).ConfigureAwait(false);
                    return response.Snapshots.Select(
                            s => new StatusNode(
                                beeMode: s.BeeMode switch
                                {
                                    StatusSnapshotResponseBeeMode.Light => StatusBeeMode.Light,
                                    StatusSnapshotResponseBeeMode.Full => StatusBeeMode.Full,
                                    StatusSnapshotResponseBeeMode.UltraLight => StatusBeeMode.UltraLight,
                                    StatusSnapshotResponseBeeMode.Unknown => StatusBeeMode.Unknown,
                                    _ => throw new InvalidOperationException()
                                },
                                batchCommitment: s.BatchCommitment,
                                connectedPeers: s.ConnectedPeers,
                                isReachable: s.IsReachable,
                                lastSyncedBlock: s.LastSyncedBlock,
                                neighborhoodSize: s.NeighborhoodSize,
                                overlay: s.Overlay,
                                proximity: s.Proximity,
                                pullsyncRate: s.PullsyncRate,
                                reserveSize: s.ReserveSize,
                                reserveSizeWithinRadius: s.ReserveSizeWithinRadius,
                                requestFailed: s.RequestFailed,
                                storageRadius: s.StorageRadius,
                                committedDepth: s.CommittedDepth,
                                isWarmingUp: s.IsWarmingUp))
                        .ToArray();
                }
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public Task SubscribeToGsocAsync(
            string reference,
            IEnumerable<SwarmSocField>? socFields = null,
            bool? cacheWrappedChunk = null,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return Task.CompletedTask;

            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    return RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.GsocSubscribeAsync(
                            address: reference,
                            swarm_soc_fieldsHeader: socFields is null ? null : string.Join(',', socFields.Select(f => f switch
                            {
                                SwarmSocField.Address => "address",
                                SwarmSocField.Identifier => "identifier",
                                SwarmSocField.Payload => "payload",
                                SwarmSocField.RecoveredPubKey => "recoveredPubKey",
                                SwarmSocField.Signature => "signature",
                                SwarmSocField.Span => "span",
                                SwarmSocField.WrappedAddress => "wrappedAddress",
                                _ => throw new ArgumentOutOfRangeException(nameof(socFields), f, null)
                            })),
                            swarm_cache_wrapped_chunkHeader: cacheWrappedChunk,
                            cancellationToken: ct),
                        cancellationToken);
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public Task SubscribeToPssAsync(
            string topic,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return Task.CompletedTask;

            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    return RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.PssSubscribeAsync(topic, ct),
                        cancellationToken);
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<EthTxHash> TopUpPostageBatchAsync(
            PostageBatchId batchId,
            BzzValue amount,
            XDaiValue? gasPrice = null,
            ulong? gasLimit = null,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return EthTxHash.Zero;

            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    return (await RunBoundedAsync(
                        Timeouts.TransactionWait,
                        ct => beeGeneratedClient.StampsTopupAsync(
                            batch_id: batchId.ToString(),
                            amount: amount.ToPlurString(),
                            gas_limit: gasLimit,
                            gas_price: gasPrice?.ToWeiString(),
                            cancellationToken: ct),
                        cancellationToken).ConfigureAwait(false)).TxHash;
                case SwarmClients.Beehive:
                    return (await RunBoundedAsync(
                        Timeouts.TransactionWait,
                        ct => beehiveGeneratedClient.StampsTopupAsync(
                            batchId: batchId.ToString(),
                            amount: amount.ToPlurString(),
                            gas_Limit: gasLimit,
                            gas_Price: gasPrice?.ToWeiString(),
                            cancellationToken: ct),
                        cancellationToken).ConfigureAwait(false)).TxHash;
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<string> TryConnectToPeerAsync(
            string peerId,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return "";

            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    //a round trip to the peer, dialed first when not connected: the bounds of a connection
                    return (await RunBoundedAsync(
                        Timeouts.PeerDial,
                        ct => beeGeneratedClient.PingpongAsync(peerId, ct),
                        cancellationToken).ConfigureAwait(false)).Rtt;
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<FileResponse?> TryGetFeedAsync(
            EthAddress owner,
            SwarmFeedTopic topic,
            long? at = null,
            ulong? after = null,
            int? afterLevel = null,
            SwarmFeedType type = SwarmFeedType.Sequence,
            bool? onlyRootChunk = null,
            bool? cache = null,
            RedundancyStrategy? redundancyStrategy = null,
            bool? redundancyFallbackMode = null,
            string? chunkRetrievalTimeout = null,
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    try
                    {
                        var response = await RunBoundedAsync(
                            Timeouts.ChunkRetrieval,
                            ct => beeGeneratedClient.FeedsGetAsync(
                                owner: owner.ToString(),
                                topic: topic.ToString(),
                                at: at,
                                after: after,
                                type: type.ToString(),
                                swarm_only_root_chunk: onlyRootChunk,
                                swarm_cache: cache,
                                swarm_redundancy_strategy: (SwarmRedundancyStrategy?)redundancyStrategy,
                                swarm_redundancy_fallback_mode: redundancyFallbackMode,
                                swarm_chunk_retrieval_timeout: chunkRetrievalTimeout,
                                cancellationToken: ct),
                            cancellationToken).ConfigureAwait(false);
                        return new FileResponse(
                            new SwarmResponseHeaders(response.Headers),
                            response.Stream);
                    }
                    catch (SwarmSdkApiException e) when (e.StatusCode == 404)
                    {
                        return null;
                    }
                case SwarmClients.Beehive:
                    try
                    {
                        var response = await RunBoundedAsync(
                            Timeouts.ChunkRetrieval,
                            ct => beehiveGeneratedClient.FeedsGetAsync(
                                owner: owner.ToString(),
                                topic: topic.ToString(),
                                at: at,
                                after: after,
                                afterLevel: afterLevel,
                                swarm_Only_Root_Chunk: onlyRootChunk,
                                swarm_Redundancy_Strategy: (Clients.Beehive.RedundancyStrategy?)redundancyStrategy,
                                swarm_Redundancy_Fallback_Mode: redundancyFallbackMode,
                                type: (Clients.Beehive.SwarmFeedType?)type,
                                cancellationToken: ct),
                            cancellationToken).ConfigureAwait(false);
                        return new FileResponse(
                            new SwarmResponseHeaders(response.Headers),
                            response.Stream);
                    }
                    catch (SwarmSdkApiException e) when (e.StatusCode == 404)
                    {
                        return null;
                    }
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<SwarmResponseHeaders?> TryGetFileHeadersAsync(
            SwarmAddress address,
            long? actTimestamp = null,
            string? actPublisher = null,
            string? actHistoryAddress = null, 
            RedundancyLevel? redundancyLevel = null,
            RedundancyStrategy? redundancyStrategy = null, 
            bool? redundancyStrategyFallback = null,
            bool? cache = null,
            string? chunkRetrievalTimeout = null,
            CancellationToken cancellationToken = default)
        {
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    try
                    {
                        var response = address.HasPath ?
                            await RunBoundedAsync(
                                Timeouts.ChunkRetrieval,
                                ct => beeGeneratedClient.BzzHeadAsync(
                                    address: address.Reference.ToString(),
                                    path: address.Path,
                                    swarm_redundancy_level: (SwarmRedundancyLevel?)redundancyLevel,
                                    swarm_redundancy_strategy: (SwarmRedundancyStrategy?)redundancyStrategy,
                                    swarm_redundancy_fallback_mode: redundancyStrategyFallback,
                                    cancellationToken: ct),
                                cancellationToken).ConfigureAwait(false) :
                
                            await RunBoundedAsync(
                                Timeouts.ChunkRetrieval,
                                ct => beeGeneratedClient.BzzHeadAsync(
                                    address: address.Reference.ToString(),
                                    swarm_cache: cache,
                                    swarm_act_timestamp: actTimestamp,
                                    swarm_act_publisher: actPublisher,
                                    swarm_act_history_address: actHistoryAddress,
                                    swarm_redundancy_level: (SwarmRedundancyLevel?)redundancyLevel,
                                    swarm_redundancy_strategy: (SwarmRedundancyStrategy?)redundancyStrategy,
                                    swarm_redundancy_fallback_mode: redundancyStrategyFallback,
                                    swarm_chunk_retrieval_timeout: chunkRetrievalTimeout,
                                    cancellationToken: ct),
                                cancellationToken).ConfigureAwait(false);
                        return new SwarmResponseHeaders(response.Headers);
                    }
                    catch (SwarmSdkApiException e) when (e.StatusCode == 404)
                    {
                        return null;
                    }
                case SwarmClients.Beehive:
                    try
                    {
                        var response = await RunBoundedAsync(
                            Timeouts.ChunkRetrieval,
                            ct => beehiveGeneratedClient.BzzHeadAsync(
                                address.ToString(),
                                swarm_Redundancy_Level: (Clients.Beehive.RedundancyLevel?)redundancyLevel,
                                swarm_Redundancy_Strategy: (Clients.Beehive.RedundancyStrategy?)redundancyStrategy,
                                swarm_Redundancy_Fallback_Mode: redundancyStrategyFallback,
                                cancellationToken: ct),
                            cancellationToken).ConfigureAwait(false);
                        return new SwarmResponseHeaders(response.Headers);
                    }
                    catch (SwarmSdkApiException e) when (e.StatusCode == 404)
                    {
                        return null;
                    }
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<long?> TryGetFileSizeAsync(
            SwarmAddress address,
            long? actTimestamp = null,
            string? actPublisher = null,
            string? actHistoryAddress = null, 
            RedundancyLevel? redundancyLevel = null,
            RedundancyStrategy? redundancyStrategy = null, 
            bool? redundancyStrategyFallback = null,
            bool? cache = null,
            string? chunkRetrievalTimeout = null,
            CancellationToken cancellationToken = default)
        {
            var headers = await TryGetFileHeadersAsync(
                address: address,
                actTimestamp: actTimestamp,
                actPublisher: actPublisher,
                actHistoryAddress: actHistoryAddress,
                redundancyLevel: redundancyLevel,
                redundancyStrategy: redundancyStrategy,
                redundancyStrategyFallback: redundancyStrategyFallback,
                cache: cache,
                chunkRetrievalTimeout: chunkRetrievalTimeout,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return headers?.ContentLength;
        }

        public async Task UpdatePostageBatchLabelAsync(
            PostageBatchId batchId,
            string label,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return;

            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    await RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.StampsPatchAsync(
                            new Body { Label = label },
                            batchId.ToString(),
                            ct),
                        cancellationToken).ConfigureAwait(false);
                    break;
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public Task UpdateTagAsync(
            TagId id,
            SwarmHash? hash = null,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return Task.CompletedTask;

            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    return RunBoundedAsync(
                        Timeouts.Local,
                        ct => beeGeneratedClient.TagsPatchAsync(
                            id: id.Value,
                            body: hash.HasValue ? new Address { Address1 = hash.Value.ToString() } : null,
                            cancellationToken: ct),
                        cancellationToken);
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<SwarmReference> UploadBytesAsync(
            Stream body,
            PostageBatchId batchId,
            ushort? compactLevel = 0,
            TagId? tagId = null,
            bool? pin = null,
            bool? encrypt = null,
            bool? act = null,
            string? actHistoryAddress = null,
            bool? deferredUpload = null,
            RedundancyLevel redundancyLevel = RedundancyLevel.None,
            int maxUploadAttempts = 1,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(body);

            if (IsDryMode)
                return encrypt == true ? SwarmReference.EncryptedZero : SwarmReference.PlainZero;

            // Retrying needs to resend the same data, so a non-seekable stream cannot be rewound.
            if (maxUploadAttempts > 1 && !body.CanSeek)
                throw new ArgumentException(
                    "A seekable stream is required to retry the upload; set maxUploadAttempts to 1 for non-seekable streams.",
                    nameof(body));
            var startPosition = body.CanSeek ? body.Position : 0L;

            return await UploadRetrier.ExecuteWithRetryAsync(
                async attemptCt =>
                {
                    if (body.CanSeek)
                        body.Position = startPosition;
                    switch (ApiCompatibility)
                    {
                        case SwarmClients.Bee:
                            return (await RunBoundedAsync(
                                Timeouts.ContentTransfer,
                                ct => beeGeneratedClient.BytesPostAsync(
                                    swarm_postage_batch_id: batchId.ToString(),
                                    swarm_tag: tagId?.Value,
                                    swarm_pin: pin,
                                    swarm_deferred_upload: deferredUpload,
                                    swarm_encrypt: encrypt,
                                    swarm_redundancy_level: (SwarmRedundancyLevel)redundancyLevel,
                                    swarm_act: act,
                                    swarm_act_history_address: actHistoryAddress,
                                    body: body,
                                    cancellationToken: ct),
                                attemptCt).ConfigureAwait(false)).Reference;
                        case SwarmClients.Beehive:
                            return (await RunBoundedAsync(
                                Timeouts.ContentTransfer,
                                ct => beehiveGeneratedClient.BytesPostAsync(
                                    swarm_Postage_Batch_Id: batchId.ToString(),
                                    body: body,
                                    swarm_Compact_Level: compactLevel,
                                    swarm_Encrypt: encrypt,
                                    swarm_Pin: pin,
                                    swarm_Redundancy_Level: (Clients.Beehive.RedundancyLevel?)redundancyLevel,
                                    cancellationToken: ct),
                                attemptCt).ConfigureAwait(false)).Reference;
                        default:
                            throw new InvalidOperationException();
                    }
                },
                maxAttempts: maxUploadAttempts,
                timeProvider: timeProvider,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        public async Task<SwarmHash> UploadChunkAsync(
            SwarmCac chunk,
            PostageBatchId? batchId,
            TagId? tagId = null,
            PostageStamp? presignedPostageStamp = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(chunk);

            using var memoryStream = new MemoryStream(chunk.GetFullPayloadToByteArray());
            return await UploadChunkAsync(
                memoryStream,
                batchId,
                tagId,
                presignedPostageStamp,
                cancellationToken).ConfigureAwait(false);
        }

        public async Task<SwarmHash> UploadChunkAsync(
            Stream chunkData,
            PostageBatchId? batchId,
            TagId? tagId = null,
            PostageStamp? presignedPostageStamp = null,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return SwarmHash.Zero;

            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    return (await RunBoundedAsync(
                        Timeouts.ChunkPush,
                        ct => beeGeneratedClient.ChunksPostAsync(
                            swarm_tag: tagId?.Value,
                            swarm_postage_batch_id: batchId?.ToString(),
                            swarm_postage_stamp: presignedPostageStamp?.ToString(),
                            body: chunkData,
                            cancellationToken: ct),
                        cancellationToken).ConfigureAwait(false)).Reference;
                case SwarmClients.Beehive:
                    return (await RunBoundedAsync(
                        Timeouts.ChunkPush,
                        ct => beehiveGeneratedClient.ChunksPostAsync(
                            body: chunkData,
                            swarm_Postage_Batch_Id: batchId?.ToString(),
                            swarm_Postage_Stamp: presignedPostageStamp?.ToString(),
                            cancellationToken: ct),
                        cancellationToken).ConfigureAwait(false)).Reference;
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<SwarmReference> UploadDirectoryAsync(
            string directoryPath,
            PostageBatchId batchId,
            ushort? compactLevel = 0,
            TagId? tagId = null,
            bool? pin = null,
            bool? encrypt = null,
            string? indexDocument = null,
            string? errorDocument = null,
            bool? deferredUpload = null,
            RedundancyLevel redundancyLevel = RedundancyLevel.None,
            bool? act = null,
            string? actHistoryAddress = null,
            int maxUploadAttempts = 1,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return encrypt == true ? SwarmReference.EncryptedZero : SwarmReference.PlainZero;

            // Create tar file once; the seekable stream is rewound before each attempt.
            using var memoryStream = new MemoryStream();
            await TarFile.CreateFromDirectoryAsync(directoryPath, memoryStream, false, cancellationToken).ConfigureAwait(false);

            // Try set index document.
            if (indexDocument is null &&
                File.Exists(Path.Combine(directoryPath, "index.html")))
                indexDocument = "index.html";

            // Upload directory.
            return await UploadRetrier.ExecuteWithRetryAsync(
                async attemptCt =>
                {
                    memoryStream.Position = 0;
                    switch (ApiCompatibility)
                    {
                        case SwarmClients.Bee:
                            return (await RunBoundedAsync(
                                Timeouts.ContentTransfer,
                                ct => beeGeneratedClient.BzzPostAsync(
                                    name: null,
                                    swarm_tag: tagId?.Value,
                                    swarm_pin: pin,
                                    swarm_encrypt: encrypt,
                                    content_Type: "application/x-tar",
                                    swarm_collection: true,
                                    swarm_index_document: indexDocument,
                                    swarm_error_document: errorDocument,
                                    swarm_postage_batch_id: batchId.ToString(),
                                    swarm_deferred_upload: deferredUpload,
                                    swarm_redundancy_level: (SwarmRedundancyLevel)redundancyLevel,
                                    swarm_act: act,
                                    swarm_act_history_address: actHistoryAddress,
                                    body: memoryStream,
                                    cancellationToken: ct),
                                attemptCt).ConfigureAwait(false)).Reference;
                        case SwarmClients.Beehive:
                            return (await RunBoundedAsync(
                                Timeouts.ContentTransfer,
                                ct => beehiveGeneratedClient.BzzPostAsync(
                                    body: new FileParameter(
                                        data: memoryStream,
                                        fileName: null,
                                        contentType: "application/x-tar"),
                                    swarm_Postage_Batch_Id: batchId.ToString(),
                                    swarm_Compact_Level: compactLevel,
                                    swarm_Encrypt: encrypt,
                                    swarm_Pin: pin,
                                    swarm_Redundancy_Level: (Clients.Beehive.RedundancyLevel)redundancyLevel,
                                    swarm_Collection: true,
                                    swarm_Index_Document: indexDocument,
                                    swarm_Error_Document: errorDocument,
                                    cancellationToken: ct),
                                attemptCt).ConfigureAwait(false)).Reference;
                        default:
                            throw new InvalidOperationException();
                    }
                },
                maxAttempts: maxUploadAttempts,
                timeProvider: timeProvider,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        public async Task<SwarmHash> UpdateFeedAsync(
            SwarmFeedTopic topic,
            SwarmFeedType type,
            ReadOnlyMemory<byte> data,
            ISigner signer,
            PostageBatchId batchId,
            SwarmFeedIndexBase? knownNearIndex = null,
            TagId? tagId = null,
            bool deferredUpload = false,
            bool? pin = null,
            DateTimeOffset? timestamp = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(signer);

            // The feed owner is the signer's address.
            var owner = signer.PublicAddress;
            SwarmFeedBase feed = type switch
            {
                SwarmFeedType.Epoch => new SwarmEpochFeed(owner, topic),
                SwarmFeedType.Sequence => new SwarmSequenceFeed(owner, topic),
                _ => throw new ArgumentOutOfRangeException(nameof(type), type, null)
            };

            // Resolve the next index against the node, build the update with the given data
            // (passed to the feed as-is) and sign it as a SOC.
            var chunkBmt = new SwarmChunkBmt();
            var feedChunk = await feed.BuildNextFeedChunkAsync(
                data,
                knownNearIndex,
                new SwarmClientChunkStore(this),
                chunkBmt,
                timestamp,
                cancellationToken).ConfigureAwait(false);
            feedChunk.Sign(signer, chunkBmt.Hasher);

            return await UploadSocAsync(
                feedChunk,
                batchId,
                tagId: tagId,
                deferredUpload: deferredUpload,
                pin: pin,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        public async Task<SwarmHash> UploadFeedManifestAsync(
            SwarmFeedBase feed,
            PostageBatchId batchId,
            ushort? compactLevel = 0,
            bool pin = false,
            bool? act = null,
            string? actHistoryAddress = null,
            RedundancyLevel redundancyLevel = RedundancyLevel.None,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(feed);
            
            if (IsDryMode)
                return SwarmHash.Zero;
            
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    return (await RunBoundedAsync(
                        Timeouts.ChunkPush,
                        ct => beeGeneratedClient.FeedsPostAsync(
                            owner: feed.Owner.ToString(),
                            topic: feed.Topic.ToString(),
                            type: feed.Type.ToString(),
                            swarm_pin: pin,
                            swarm_postage_batch_id: batchId.ToString(),
                            swarm_act: act,
                            swarm_act_history_address: actHistoryAddress,
                            swarm_redundancy_level: (SwarmRedundancyLevel)redundancyLevel,
                            cancellationToken: ct),
                        cancellationToken).ConfigureAwait(false)).Reference;
                case SwarmClients.Beehive:
                    return (await RunBoundedAsync(
                        Timeouts.ChunkPush,
                        ct => beehiveGeneratedClient.FeedsPostAsync(
                            owner: feed.Owner.ToString(),
                            topic: feed.Topic.ToString(),
                            swarm_Postage_Batch_Id: batchId.ToString(),
                            swarm_Compact_Level: compactLevel,
                            swarm_Pin: pin,
                            type: (Clients.Beehive.SwarmFeedType?)feed.Type,
                            cancellationToken: ct),
                        cancellationToken).ConfigureAwait(false)).Reference;
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<SwarmReference> UploadFileAsync(
            Stream content,
            PostageBatchId batchId,
            ushort? compactLevel = 0,
            string? name = null,
            string? contentType = null,
            bool isFileCollection = false,
            TagId? tagId = null,
            bool? pin = null,
            bool? encrypt = null,
            string? indexDocument = null,
            string? errorDocument = null,
            bool? deferredUpload = null,
            RedundancyLevel redundancyLevel = RedundancyLevel.None,
            int maxUploadAttempts = 1,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(content);

            if (IsDryMode)
                return encrypt == true ? SwarmReference.EncryptedZero : SwarmReference.PlainZero;

            // Retrying needs to resend the same data, so a non-seekable stream cannot be rewound.
            if (maxUploadAttempts > 1 && !content.CanSeek)
                throw new ArgumentException(
                    "A seekable stream is required to retry the upload; set maxUploadAttempts to 1 for non-seekable streams.",
                    nameof(content));
            var startPosition = content.CanSeek ? content.Position : 0L;

            return await UploadRetrier.ExecuteWithRetryAsync(
                async attemptCt =>
                {
                    if (content.CanSeek)
                        content.Position = startPosition;
                    switch (ApiCompatibility)
                    {
                        case SwarmClients.Bee:
                            return (await RunBoundedAsync(
                                Timeouts.ContentTransfer,
                                ct => beeGeneratedClient.BzzPostAsync(
                                    name: name,
                                    swarm_tag: tagId?.Value,
                                    swarm_pin: pin,
                                    swarm_encrypt: encrypt,
                                    content_Type: contentType,
                                    swarm_collection: isFileCollection,
                                    swarm_index_document: indexDocument,
                                    swarm_error_document: errorDocument,
                                    swarm_postage_batch_id: batchId.ToString(),
                                    swarm_deferred_upload: deferredUpload,
                                    swarm_redundancy_level: (SwarmRedundancyLevel)redundancyLevel,
                                    body: content,
                                    cancellationToken: ct),
                                attemptCt).ConfigureAwait(false)).Reference;
                        case SwarmClients.Beehive:
                            return (await RunBoundedAsync(
                                Timeouts.ContentTransfer,
                                ct => beehiveGeneratedClient.BzzPostAsync(
                                    body: new FileParameter(
                                        data: content,
                                        fileName: name,
                                        contentType: contentType),
                                    swarm_Postage_Batch_Id: batchId.ToString(),
                                    swarm_Compact_Level: compactLevel,
                                    swarm_Encrypt: encrypt,
                                    swarm_Pin: pin,
                                    swarm_Redundancy_Level: (Clients.Beehive.RedundancyLevel)redundancyLevel,
                                    swarm_Collection: isFileCollection,
                                    swarm_Index_Document: indexDocument,
                                    swarm_Error_Document: errorDocument,
                                    cancellationToken: ct),
                                attemptCt).ConfigureAwait(false)).Reference;
                        default:
                            throw new InvalidOperationException();
                    }
                },
                maxAttempts: maxUploadAttempts,
                timeProvider: timeProvider,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        public async Task<SwarmHash> UploadSocAsync(
            SwarmSoc soc,
            PostageBatchId? batchId,
            PostageStamp? presignedPostageStamp = null,
            TagId? tagId = null,
            bool deferredUpload = false,
            bool? pin = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(soc);
            if (!soc.Signature.HasValue)
                throw new InvalidOperationException("SOC is not signed");
            
            if (IsDryMode)
                return SwarmHash.Zero;

            using var bodyMemoryStream = new MemoryStream(soc.InnerChunk.SpanData.ToArray());
            
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    return (await RunBoundedAsync(
                        Timeouts.ChunkPush,
                        ct => beeGeneratedClient.SocPostAsync(
                            owner: soc.Owner.ToString(false),
                            id: soc.Identifier.ToString(),
                            sig: soc.Signature.Value.ToString(),
                            body: bodyMemoryStream,
                            swarm_postage_batch_id: batchId?.ToString(),
                            swarm_postage_stamp: presignedPostageStamp?.ToString(),
                            swarm_tag: tagId?.Value,
                            swarm_pin: pin,
                            swarm_deferred_upload: deferredUpload,
                            cancellationToken: ct),
                        cancellationToken).ConfigureAwait(false)).Reference;
                case SwarmClients.Beehive:
                    return (await RunBoundedAsync(
                        Timeouts.ChunkPush,
                        ct => beehiveGeneratedClient.SocPostAsync(
                            owner: soc.Owner.ToString(false),
                            id: soc.Identifier.ToString(),
                            sig: soc.Signature.Value.ToString(),
                            body: bodyMemoryStream,
                            swarm_Postage_Batch_Id: batchId?.ToString(),
                            swarm_Postage_Stamp: presignedPostageStamp?.ToString(),
                            swarm_Pin: pin,
                            cancellationToken: ct),
                        cancellationToken).ConfigureAwait(false)).Reference;
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<EthTxHash> WalletBzzWithdrawAsync(
            BzzValue amount,
            EthAddress address,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return EthTxHash.Zero;
            
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    return (await RunBoundedAsync(
                        Timeouts.TransactionSend,
                        ct => beeGeneratedClient.WalletWithdrawAsync(
                            amount.ToPlurString(),
                            address.ToString(),
                            WithdrawCoin.Bzz,
                            ct),
                        cancellationToken).ConfigureAwait(false)).TransactionHash;
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<EthTxHash> WalletNativeCoinWithdrawAsync(
            XDaiValue amount,
            EthAddress address,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return EthTxHash.Zero;
            
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    return (await RunBoundedAsync(
                        Timeouts.TransactionSend,
                        ct => beeGeneratedClient.WalletWithdrawAsync(
                            amount.ToWeiString(),
                            address.ToString(),
                            WithdrawCoin.Nativetoken,
                            ct),
                        cancellationToken).ConfigureAwait(false)).TransactionHash;
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        public async Task<EthTxHash> WithdrawFromChequebookAsync(
            BzzValue amount,
            XDaiValue? gasPrice = null,
            CancellationToken cancellationToken = default)
        {
            if (IsDryMode)
                return EthTxHash.Zero;
            
            switch (ApiCompatibility)
            {
                case SwarmClients.Bee:
                    return (await RunBoundedAsync(
                        Timeouts.TransactionSend,
                        ct => beeGeneratedClient.ChequebookWithdrawAsync(
                            amount.ToPlurString(),
                            gasPrice?.ToWeiString(),
                            ct),
                        cancellationToken).ConfigureAwait(false)).TransactionHash;
                case SwarmClients.Beehive:
                    throw new NotSupportedException();
                default:
                    throw new InvalidOperationException();
            }
        }

        // Helpers.
        /// <summary>
        /// Build the exception of an answer the client can't accept, as the generated clients report theirs.
        /// </summary>
        private static SwarmSdkApiException BuildApiException(
            HttpResponseMessage response,
            string message,
            string? responseText,
            Exception? innerException = null) =>
            new(message,
                (int)response.StatusCode,
                responseText,
                response.Headers
                    .Concat(response.Content.Headers)
                    .ToDictionary(h => h.Key, h => h.Value),
                innerException);

        /// <summary>
        /// The postage batch of a <see cref="BatchNotUsableMessage"/> answer: the node tells nothing else of it, so its
        /// other values are unknown
        /// </summary>
        private static PostageBatchResponse BuildNotUsableBatchResponse(PostageBatchId batchId) =>
            new(new PostageBatch(
                    id: batchId,
                    amount: null,
                    blockNumber: 0,
                    depth: null,
                    exists: true,
                    isImmutable: false,
                    isUsable: false,
                    label: null,
                    ttl: TimeSpan.Zero,
                    utilization: 0),
                null);

        private static BzzValue ReadChainPrice(string plurValue)
        {
            //the node reports a big-int string, which can exceed long; a price is forced >= 1 plur
            var price = BzzValue.FromPlurString(plurValue);
            return price < MinChainPrice ? MinChainPrice : price;
        }

        /// <summary>
        /// Read a line of the answer to a pin integrity check: the result of the check of one pinned reference.
        /// A missing line is an answer that ended before it.
        /// </summary>
        private static CheckPinsResult ReadPinsCheckLine(string? line, HttpResponseMessage response)
        {
            PinCheckResponse? result;
            try
            {
                result = line is null ?
                    null :
                    JsonSerializer.Deserialize(line, BeeJsonSerializerContext.Default.PinCheckResponse);
            }
            catch (JsonException e)
            {
                throw BuildApiException(
                    response,
                    $"Could not deserialize the response body string as {typeof(PinCheckResponse).FullName}.",
                    line,
                    e);
            }
            if (result is null)
                throw BuildApiException(response, "Response was null which was not expected.", line);

            return new CheckPinsResult(
                reference: result.Reference,
                invalid: result.Invalid,
                missing: result.Missing,
                total: result.Total);
        }

        /// <summary>
        /// Run a call to the node within the bound of its operation class, linked to the caller's token.
        /// A call the node does not complete within the bound throws <see cref="SwarmClientTimeoutException"/>;
        /// a cancellation requested by the caller propagates as it is.
        /// </summary>
        private async Task<T> RunBoundedAsync<T>(
            TimeSpan timeout,
            Func<CancellationToken, Task<T>> operation,
            CancellationToken cancellationToken,
            [CallerMemberName] string operationName = "")
        {
            using var timeoutCts = new CancellationTokenSource(timeout, timeProvider);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
            try
            {
                return await operation(linkedCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException e) when (!cancellationToken.IsCancellationRequested)
            {
                throw new SwarmClientTimeoutException(
                    $"{nameof(SwarmClient)}.{operationName}",
                    timeout,
                    e);
            }
        }

        private async Task RunBoundedAsync(
            TimeSpan timeout,
            Func<CancellationToken, Task> operation,
            CancellationToken cancellationToken,
            [CallerMemberName] string operationName = "")
        {
            await RunBoundedAsync<object?>(
                timeout,
                async ct =>
                {
                    await operation(ct).ConfigureAwait(false);
                    return null;
                },
                cancellationToken,
                operationName).ConfigureAwait(false);
        }

        /// <summary>
        /// Ask the node for a pin integrity check, of a reference or of every pinned one, and answer its response
        /// once its headers are read. The body is a stream with a JSON object per line (NDJSON), one per pinned
        /// reference, written as each is checked: the generated clients read a body as a single JSON value, so the
        /// request is sent here. Bee and Beehive answer the same route with the same stream.
        /// </summary>
        private async Task<HttpResponseMessage> SendPinsCheckRequestAsync(
            SwarmReference? reference,
            CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                $"{NodeUrl.ToString().TrimEnd('/')}/pins/check{(reference.HasValue ? $"?ref={reference}" : "")}");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/x-ndjson"));

            var response = await httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK)
                return response;

            using (response)
                throw BuildApiException(
                    response,
                    $"The HTTP status code of the response was not expected ({(int)response.StatusCode}).",
                    await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        }
    }
}
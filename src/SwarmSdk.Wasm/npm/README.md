# @etherna/swarm-sdk-wasm

[SwarmSDK](https://github.com/Etherna/swarm-sdk-dotnet) compiled to WebAssembly, for the browser and Node.
It does the work of a [Swarm](https://ethswarm.org/) client on its own side, so that a Bee node only stores
and serves chunks: chunking, erasure coding, encryption, postage stamping, manifests, feeds, and downloads that
verify every chunk they read. It also drives the API of a Bee node: uploads, pins, tags, postage batches.

It is the .NET library compiled ahead of time, with a JavaScript API and its TypeScript types.

## Installation

```sh
npm install @etherna/swarm-sdk-wasm
```

## Quick start

```js
import { loadSwarmSdk } from '@etherna/swarm-sdk-wasm';

const sdk = await loadSwarmSdk();

// The reference of a file, computed here, as a Bee node does on its bzz endpoint.
const data = new TextEncoder().encode('Bzz over the world!');
const { reference } = await sdk.content.hashFile(data, { contentType: 'text/plain', fileName: 'hello.txt' });

// The file uploaded with Paranoid redundancy, its chunks stamped here with the key of the batch owner.
using stamper = sdk.createStamper({ batchId, depth: 20, privateKey });
const bee = sdk.bee('http://localhost:1633');
const upload = await bee.uploadFile(data, {
    stamper, redundancyLevel: 'paranoid', contentType: 'text/plain', fileName: 'hello.txt' });

// Read back, every chunk verified against its address, the missing ones recovered from the parities.
const file = await bee.downloadFile(upload.reference, { redundancyStrategy: 'race' });
```

`loadSwarmSdk` loads the runtime from the `_framework` directory next to the module. When a bundler moves the
module, copy `node_modules/@etherna/swarm-sdk-wasm/_framework` among the static files of the site, and give its
URL:

```js
const sdk = await loadSwarmSdk({ frameworkUrl: '/swarm-sdk/_framework/' });
```

The whole API, with its options, is in [`swarm-sdk.d.ts`](swarm-sdk.d.ts).

## Compared with the JavaScript libraries for Swarm

Every JavaScript library for Swarm published by Ethersphere, the Fair Data Society and Etherna, on what each does
without trusting a Bee node and on how fast it does it. Measured on 2 December 2026, on the same inputs, where all
the libraries compute the same chunk addresses, root references and SOC signatures, and SwarmSDK and core-sdk the
same references with every redundancy level.

### Features

✓ client side, *node* through the Bee API, *part* partly, — not at all.

| Feature | SwarmSDK | core-sdk 1.0.0 | bee-js 13.2.0 | @etherna/sdk-js 2.0.4 | cafe-utility 36.3.1 | bmt-js 2.1.0 |
|---|---|---|---|---|---|---|
| **Content** | | | | | | |
| Chunk address (BMT) | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| Content to its root reference, offline | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| Upload of a content | ✓ chunked and stamped here | — no network | node `/bytes`, `/bzz` | node `/bytes`, `/bzz` | — | — |
| File manifest, offline | ✓ | part, by hand | part, by hand | part, by hand, another reference | — | — |
| Directory with index and error documents | ✓ | part, by hand | part, Node only | part, uploaded via `/bytes` | — | — |
| Path resolution in a manifest | ✓ over verified chunks | part, parse only | part, nodes via `/bytes` | part, nodes via `/bytes` | — | — |
| Encryption | ✓ | ✓ | node | node | ✓ | — |
| Decryption | ✓ | ✓ | node | node | ✓ | — |
| Erasure coding on upload | ✓ 4 levels | ✓ 4 levels | node | — | — | — |
| Recovery from parities on download | ✓ data, prox, race | part, decoder only | node | — | — | — |
| Root replicas, upload and lookup | ✓ | part, upload only | node | — | — | — |
| Download verifying every chunk | ✓ | ✓ | — | — | — | — |
| Streaming input and output | — | ✓ | ✓ to and from node | — | ✓ input | — |
| BMT inclusion proofs | — | — | — | ✓ | — | ✓ |
| **Postage** | | | | | | |
| Stamping client side | ✓ mutable rollover too | ✓ immutable | ✓ immutable | — | — | — |
| Bucket counters saved and resumed | ✓ | ✓ | ✓ | — | — | — |
| Compaction, even buckets | ✓ | — | — | — | — | — |
| Upload evaluation: chunks, depth | ✓ | part, by size | part, by size | ✓ by collisions | — | — |
| Batch price, amount, TTL | ✓ | part, capacity | ✓ | ✓ | — | — |
| Batches: buy, top up, dilute, list | node | — | node | node | — | — |
| **Single owner chunks and feeds** | | | | | | |
| SOC signing and address | ✓ | ✓ | ✓ | ✓ | — | — |
| Sequence feed lookup | ✓ over chunks | — | node `/feeds` | node `/feeds` | — | — |
| Sequence feed update | ✓ | part, SOC only | ✓ index from node | ✓ | — | — |
| Epoch feeds | ✓ | — | — | ✓ | — | — |
| Feed manifests | ✓ offline | — | node | ✓ | — | — |
| **Node API** | | | | | | |
| Tags, pins, stewardship | node | — | node | part, no stewardship | — | — |
| Pin integrity check | node | — | — | — | — | — |
| Health, addresses, chain state | node | — | node | part, price only | — | — |
| Stake, chequebook, settlements | — | — | node | — | — | — |
| PSS, GSOC, websockets | — | — | node | — | — | — |
| Access control (ACT) | — | — | node | part, headers only | — | — |
| BPS live pub/sub | — | ✓ primitives | — | — | — | — |
| **Platform** | | | | | | |
| Cancellation (`AbortSignal`) | — | no I/O | ✓ | ✓ | — | no I/O |
| Runtime | WebAssembly, browser and Node | browser and Node | browser and Node | browser, through a bundler | browser and Node | browser and Node |
| License | LGPL-3.0 | BSD-3-Clause | BSD-3-Clause | LGPL-3.0 | MIT | MIT |

### Speed

Milliseconds per operation, lower is better: the median of three runs, each in its own process, warmed up and
then sampled for at least three seconds. Contents are pseudo-random bytes with no repeated chunk.

| Operation | SwarmSDK | core-sdk 1.0.0 | bee-js 13.2.0 | @etherna/sdk-js 2.0.4 | cafe-utility 36.3.1 | bmt-js 2.1.0 |
|---|--:|--:|--:|--:|--:|--:|
| Start-up (import and init) | 459 | 46.2 | 341 | 1,286 | 11.9 | 8.93 |
| Chunk address, 4 KB | **0.243** | 1.10 | 1.03 | 1.51 | 0.764 | 1.86 |
| SOC signed, 4 KB | **0.871** | 2.38 | 2.28 | 2.20 | — | — |
| Postage stamp of a chunk | **0.381** | 1.50 | — | — | — | — |
| File of 1 KB with its manifest | **1.31** | 4.54 | — | 6.29 | — | — |
| 1 MB to its reference | **80.7** | 288 | 297 | 406 | 198 | 411 |
| 16 MB to its reference | **1,172** | 4,585 | 4,663 | 6,583 | 3,208 | 6,380 |
| 64 MB to its reference | **4,585** | 18,862 | 18,696 | 27,496 | 12,974 | 26,304 |
| 1 MB, Medium redundancy | **101** | 410 | — | — | — | — |
| 1 MB, Strong redundancy | **119** | 558 | — | — | — | — |
| 1 MB, Insane redundancy | **140** | 694 | — | — | — | — |
| 1 MB, Paranoid redundancy | **361** | 1,773 | — | — | — | — |
| 16 MB, Medium redundancy | **1,380** | 6,493 | — | — | — | — |
| 16 MB, Paranoid redundancy | **4,859** | 29,412 | — | — | — | — |
| 1 MB encrypted | **170** | 1,423 | 843 | — | 745 | — |
| 16 MB encrypted | **2,427** | 22,420 | 13,696 | — | 11,932 | — |
| 1 MB, every chunk stamped | **188** | 611 | — | — | — | — |
| 16 MB, every chunk stamped | **2,627** | 9,890 | — | — | — | — |
| 16 MB downloaded, every chunk verified | **3,314** | 6,595 | — | — | — | — |
| Download size, brotli | 3.6 MB | 27 KB | 137 KB | 203 KB | 24 KB | 40 KB |

A dash is an operation the library doesn't do client side. Intel Core i7-10875H capped at 2.3 GHz (no turbo),
Linux, Node 26.13, every run pinned on one core; downloads read from a local server answering `/chunks` like a
Bee node, so the network is not what is measured. SwarmSDK is this package; the JavaScript libraries are their
versions on npm on that day.

### Worth knowing

- SwarmSDK pays for its speed in size and start-up: 3.6 MB to download and about half a second to start,
  against tens of milliseconds for the plain JavaScript libraries.
- A call that chunks a content costs SwarmSDK about a millisecond however small the content is: large contents
  absorb it, a file of 1 KB doesn't.
- The unreleased head of core-sdk (2 December 2026) is about 1.5 times faster than its 1.0.0, and builds a file
  of 1 KB with its manifest in 0.5 ms against 1.3 ms of SwarmSDK.
- bee-js 13.2.0 runs an older core-sdk (0.2.2), with no erasure coding in its chunk splitter: it leaves
  redundancy, encryption and stamping of uploads to the node.
- A file manifest built by @etherna/sdk-js has another reference than the one Bee builds for the same file. It is
  still a valid manifest, and SwarmSDK resolves it. @etherna/sdk-js declares only a `module` entry point:
  bundlers load it, a plain import in Node doesn't.

The scripts are in
[`test/SwarmSdk.Wasm.Benchmark`](https://github.com/Etherna/swarm-sdk-dotnet/tree/main/test/SwarmSdk.Wasm.Benchmark):
`node run.mjs <wwwroot>` measures every library on your machine.

## License

SwarmSDK is free software, under the [GNU Lesser General Public License](COPYING.LESSER) version 3 or (at your
option) any later version, which extends the [GNU General Public License](COPYING).

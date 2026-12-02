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

// Runs one benchmark case on one library, in its own process, and prints one JSON line: the median time of an
// operation over the samples taken after a warm up, the result of the last run (a reference, a signature, a
// length) to compare across the libraries, and the peak resident memory of the process. A library that has no
// way to do the operation client side prints "unsupported".
// Usage: node bench.mjs <publish directory>/wwwroot <library> <case> [chunk server url]
// The library core-sdk-local loads the module at CORE_SDK_MODULE: a local build of @ethersphere/core-sdk.

import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { DownloadSize, deterministicBytes } from './data.mjs';

const [wwwroot, library, caseName, chunkServerUrl] = process.argv.slice(2);
const MB = 1024 * 1024;
const privateKey = '11'.repeat(32);
const batchId = 'ab'.repeat(32);
const identifier = 'cd'.repeat(32);

const toHex = bytes => Buffer.from(bytes).toString('hex');
const normalize = value => (typeof value === 'string' ? value : value.toHex?.() ?? toHex(value.toUint8Array?.() ?? value))
    .replace(/^0x/, '')
    .toLowerCase();

async function loadLibrary(name) {
    switch (name) {
        case 'swarmsdk': {
            const { loadSwarmSdk } = await import(pathToFileURL(path.resolve(wwwroot, 'swarm-sdk.js')).href);
            return await loadSwarmSdk();
        }
        case 'bee-js': return await import('@ethersphere/bee-js');
        case 'bmt-js': return (await import('@fairdatasociety/bmt-js')).default;
        case 'cafe-utility': return await import('cafe-utility');
        case 'core-sdk': return await import('@ethersphere/core-sdk');
        case 'core-sdk-local': return await import(pathToFileURL(path.resolve(process.env.CORE_SDK_MODULE)).href);
        //the package declares only a "module" entry point, which bundlers read and Node doesn't
        case 'etherna-sdk-js': return await import('./node_modules/@etherna/sdk-js/dist/index.js');
    }
    throw new Error(`Unknown library ${name}`);
}

async function measure(run, { minTime = 3000, minSamples = 5, maxSamples = 400, warmTime = 1000, sampleMs = 20 }) {
    //warm up, then repeat a fast operation within a sample so that the sample lasts about sampleMs
    let result;
    const warmStart = performance.now();
    let warmRuns = 0;
    do {
        result = await run();
        warmRuns++;
    } while (performance.now() - warmStart < warmTime || warmRuns < 2);
    const runsPerSample = Math.max(1, Math.floor(sampleMs / ((performance.now() - warmStart) / warmRuns)));

    const samples = [];
    const start = performance.now();
    while ((performance.now() - start < minTime || samples.length < minSamples) && samples.length < maxSamples) {
        const sampleStart = performance.now();
        for (let i = 0; i < runsPerSample; i++)
            result = await run();
        samples.push((performance.now() - sampleStart) / runsPerSample);
    }
    samples.sort((a, b) => a - b);
    return { result, medianMs: samples[samples.length >> 1], minMs: samples[0], samples: samples.length };
}

// The cases, each one a function per library. L is the loaded library.
function buildCases(L) {
    const lib = library === 'core-sdk-local' ? 'core-sdk' : library;
    const state = {};
    const bee = () => state.bee ??= new L.Bee('http://127.0.0.1:1633'); //never called: chunks are built offline
    const cases = {};

    // A full chunk: its BMT address.
    const chunkData = deterministicBytes(4096, 7);
    const spanAndData = new Uint8Array(8 + chunkData.length);
    new DataView(spanAndData.buffer).setBigUint64(0, BigInt(chunkData.length), true);
    spanAndData.set(chunkData, 8);
    cases['chunk-hash'] = {
        'swarmsdk': () => L.content.chunkAddress(spanAndData),
        'bee-js': () => bee().makeContentAddressedChunk(chunkData).address,
        'bmt-js': () => L.makeChunk(chunkData).address(),
        'cafe-utility': () => {
            const chunk = new L.Chunk(4096n);
            chunk.writer.write(new L.Uint8ArrayReader(chunkData));
            return chunk.hash();
        },
        'core-sdk': () => L.calculateChunkAddress(spanAndData),
        'etherna-sdk-js': () => L.bmtHash(spanAndData),
    }[lib];

    // Contents chunked to their root reference: plain, with each redundancy level, encrypted, and stamped.
    const levels = { medium: 1, strong: 2, insane: 3, paranoid: 4 };
    for (const [size, length] of Object.entries({ '1mb': MB, '16mb': 16 * MB, '64mb': 64 * MB })) {
        let content;
        const data = () => content ??= deterministicBytes(length);
        cases[`hash-${size}`] = {
            'swarmsdk': async () => (await L.content.hashBytes(data())).reference,
            'bee-js': async () => (await L.ChunkSplitter.root(data())).hash(),
            'bmt-js': () => L.makeChunkedFile(data()).address(),
            'cafe-utility': async () => (await L.ChunkSplitter.root(data())).hash(),
            'core-sdk': () => L.ChunkSplitter.split(data()),
            'etherna-sdk-js': () => L.makeChunkedFile(data()).address(),
        }[lib];

        if (size === '64mb')
            continue;
        for (const [level, levelNumber] of Object.entries(levels))
            cases[`hash-${size}-${level}`] = {
                'swarmsdk': async () => (await L.content.hashBytes(data(), { redundancyLevel: level })).reference,
                'core-sdk': () => L.ChunkSplitter.split(data(), { redundancyLevel: levelNumber }),
            }[lib];

        //the keys are random: compare the length of the reference, 64 bytes
        cases[`hash-${size}-encrypted`] = {
            'swarmsdk': async () => (await L.content.hashBytes(data(), { encrypt: true })).reference.length,
            'bee-js': async () => normalize((await L.ChunkSplitter.encryptedRoot(data())).address).length + 64,
            'cafe-utility': async () => toHex((await L.ChunkSplitter.encryptedRoot(data())).address).length + 64,
            'core-sdk': async () => normalize(await L.ChunkSplitter.split(data(), { encrypted: true })).length,
        }[lib];

        //every chunk stamped with the key of the owner of an immutable batch
        cases[`stamped-${size}`] = {
            'swarmsdk': async () => {
                const stamper = L.createStamper({ batchId, depth: 24, immutable: true, privateKey });
                try {
                    return (await L.content.hashBytes(data(), { stamper })).reference;
                } finally {
                    stamper.dispose();
                }
            },
            'core-sdk': async () => {
                const stamper = L.Stamper.fromBlank(privateKey, batchId, 24);
                return L.ChunkSplitter.split(data(), {
                    onChunk: async chunk => {
                        L.convertEnvelopeToMarshaledStamp(stamper.stamp(chunk.address.toUint8Array()));
                    },
                });
            },
        }[lib];
    }

    // A stamp of a chunk address, by a stamper kept across the runs.
    const addresses = Array.from({ length: 4096 }, (_, i) => deterministicBytes(32, i + 1));
    const hexAddresses = addresses.map(toHex);
    let next = 0;
    cases['stamp'] = {
        'swarmsdk': () => (state.stamper ??= L.createStamper({ batchId, depth: 24, immutable: true, privateKey }))
            .stamp(hexAddresses[next++ & 4095]).length,
        'core-sdk': () => L.convertEnvelopeToMarshaledStamp(
            (state.stamper ??= L.Stamper.fromBlank(privateKey, batchId, 24)).stamp(addresses[next++ & 4095])).length,
    }[lib];

    // A single owner chunk wrapping a full chunk, signed: compare the signatures (RFC 6979, deterministic).
    cases['soc-sign'] = {
        'swarmsdk': () => toHex(L.soc.sign(identifier, chunkData, privateKey).subarray(32, 97)),
        'bee-js': () => {
            const cac = bee().makeContentAddressedChunk(chunkData);
            return normalize(bee().makeSingleOwnerChunk(cac.address, cac.span, cac.payload, identifier, privateKey).signature);
        },
        'core-sdk': () => normalize(L.makeSingleOwnerChunk(
            L.makeContentAddressedChunk(chunkData), identifier, BigInt('0x' + privateKey)).signature),
        'etherna-sdk-js': async () => {
            const client = state.client ??= new L.BeeClient('http://127.0.0.1:1633', { signer: '0x' + privateKey });
            const chunk = L.makeChunk(chunkData);
            const soc = await client.soc.makeSingleOwnerChunk(
                { data: () => chunk.data(), span: () => chunk.span(), payload: () => chunk.payload, address: () => chunk.address() },
                Uint8Array.from(Buffer.from(identifier, 'hex')));
            return toHex(typeof soc.signature === 'function' ? soc.signature() : soc.signature);
        },
    }[lib];

    // A file of 1 KB with its manifest, as a bee node builds it on its bzz endpoint.
    const file = deterministicBytes(1024, 3);
    const metadata = { 'Content-Type': 'application/octet-stream', Filename: 'file.bin' };
    const clearObfuscationKeys = node => {
        node.obfuscationKey = new Uint8Array(32);
        for (const fork of node.forks.values())
            clearObfuscationKeys(fork.node);
    };
    cases['file-manifest'] = {
        'swarmsdk': async () => (await L.content.hashFile(file, { contentType: metadata['Content-Type'], fileName: metadata.Filename })).reference,
        'core-sdk': async () => {
            const node = new L.MantarayNode();
            node.addFork('/', new Uint8Array(32), { 'website-index-document': metadata.Filename });
            node.addFork(metadata.Filename, await L.ChunkSplitter.split(file), metadata);
            clearObfuscationKeys(node); //random by default, which makes every reference different
            return node.calculateSelfAddress();
        },
        'etherna-sdk-js': async () => {
            const node = new L.MantarayNode();
            node.addFork(L.encodePath('/'), new Uint8Array(32), { 'website-index-document': metadata.Filename });
            node.addFork(L.encodePath(metadata.Filename), L.makeChunkedFile(file).address(), metadata);
            return node.save(async data => L.makeChunkedFile(data).address());
        },
    }[lib];

    // A download of 16 MB from the chunk server, every chunk verified against its address.
    const reference = async () => state.reference ??= await (await fetch(`${chunkServerUrl}/ref`)).text();
    cases['download-16mb'] = chunkServerUrl && {
        'swarmsdk': async () => (await L.bee(chunkServerUrl).downloadBytes(await reference(), { redundancyLevel: 'none' })).length,
        'core-sdk': async () => (await L.ChunkJoiner.collect(
            await reference(),
            async address => new Uint8Array(await (await fetch(`${chunkServerUrl}/chunks/${normalize(address)}`)).arrayBuffer()),
            { verify: true })).length,
    }[lib];

    return cases;
}

const options = name =>
    name.includes('64mb') ? { minTime: 0, minSamples: 3, warmTime: 0 }
    : name.includes('16mb') ? { minTime: 4000, minSamples: 5 }
    : {};

const loadStart = performance.now();
const L = await loadLibrary(library);
const loadMs = performance.now() - loadStart;
const peakRssMb = () => process.resourceUsage().maxRSS / 1024;
const print = values => console.log(JSON.stringify({ library, case: caseName, ...values }));

if (caseName === 'load') {
    print({ ok: true, medianMs: loadMs, peakRssMb: peakRssMb() });
    process.exit(0);
}
const run = buildCases(L)[caseName];
if (!run) {
    print({ ok: false, note: 'unsupported' });
    process.exit(0);
}
try {
    const { result, ...timing } = await measure(run, options(caseName));
    print({ ok: true, ...timing, result: typeof result === 'number' ? result : normalize(result), peakRssMb: peakRssMb() });
} catch (error) {
    print({ ok: false, note: String(error?.stack ?? error).slice(0, 500) });
}
//the timers of the WebAssembly runtime would keep the process alive
process.exit(0);

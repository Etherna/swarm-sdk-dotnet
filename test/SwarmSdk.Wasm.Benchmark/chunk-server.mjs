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

// Serves the chunks of the download benchmark as a bee node does: GET /chunks/<address>, and GET /ref for the
// reference of the content. The content is the 16 MB of bench.mjs, chunked once at startup.
// Usage: node chunk-server.mjs <port>

import http from 'node:http';
import { ChunkSplitter } from '@ethersphere/core-sdk';
import { DownloadSize, deterministicBytes } from './data.mjs';

const chunks = new Map();
const reference = (await ChunkSplitter.split(deterministicBytes(DownloadSize), {
    onChunk: async chunk => { chunks.set(chunk.address.toHex(), Buffer.from(chunk.data)); },
})).toHex();

http.createServer((req, res) => {
    const [, root, address] = req.url.split('?')[0].split('/');
    if (req.method === 'GET' && root === 'ref')
        return res.end(reference);
    if (req.method === 'GET' && root === 'chunks' && chunks.has(address)) {
        res.writeHead(200, { 'content-type': 'binary/octet-stream' });
        return res.end(chunks.get(address));
    }
    res.writeHead(404, { 'content-type': 'application/json' });
    res.end('{"code":404,"message":"not found"}');
}).listen(Number(process.argv[2]), '127.0.0.1', () => console.log(`ready ${reference} ${chunks.size}`));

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

// Runs every case on every library, each run in its own process, the repetitions interleaved so that a drift
// of the machine spreads over all of them, and prints a markdown table of the median of the repetitions, with
// the cases whose libraries disagree on the result. On Linux, BENCH_CPU pins the runs on a core (taskset) and
// BENCH_SERVER_CPU the chunk server on another.
// Usage: node run.mjs <publish directory>/wwwroot [results.jsonl] [repetitions]

import { execFileSync, spawn } from 'node:child_process';
import { appendFileSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const [wwwroot, output = 'results.jsonl', repetitions = '3'] = process.argv.slice(2);
if (!wwwroot) {
    console.error('Usage: node run.mjs <publish directory>/wwwroot [results.jsonl] [repetitions]');
    process.exit(2);
}

const libraries = (process.env.BENCH_LIBRARIES ??
    'swarmsdk core-sdk bee-js etherna-sdk-js cafe-utility bmt-js').split(' ');
const cases = (process.env.BENCH_CASES ?? [
    'load', 'chunk-hash', 'soc-sign', 'stamp', 'file-manifest',
    'hash-1mb', 'hash-16mb', 'hash-64mb',
    'hash-1mb-medium', 'hash-1mb-strong', 'hash-1mb-insane', 'hash-1mb-paranoid',
    'hash-16mb-medium', 'hash-16mb-paranoid',
    'hash-1mb-encrypted', 'hash-16mb-encrypted',
    'stamped-1mb', 'stamped-16mb',
    'download-16mb',
].join(' ')).split(' ');
const pinned = (cpu, command, args) => cpu ? ['taskset', ['-c', cpu, command, ...args]] : [command, args];

// The chunk server of the download case.
const port = 41633;
const server = spawn(...pinned(process.env.BENCH_SERVER_CPU, process.execPath, [path.join(here, 'chunk-server.mjs'), String(port)]),
    { stdio: ['ignore', 'pipe', 'inherit'] });
await new Promise((resolve, reject) => {
    server.stdout.on('data', data => String(data).startsWith('ready') && resolve());
    server.on('exit', code => reject(new Error(`Chunk server exited with ${code}`)));
});

writeFileSync(output, '');
try {
    for (let repetition = 1; repetition <= Number(repetitions); repetition++)
        for (const caseName of cases)
            for (const library of libraries) {
                console.error(`${new Date().toISOString().slice(11, 19)} ${repetition} ${caseName} ${library}`);
                const line = execFileSync(...pinned(process.env.BENCH_CPU, process.execPath, [
                    '--max-old-space-size=8192', path.join(here, 'bench.mjs'), wwwroot, library, caseName, `http://127.0.0.1:${port}`,
                ]), { cwd: here, encoding: 'utf8', maxBuffer: 1 << 20 }).trim();
                appendFileSync(output, JSON.stringify({ repetition, ...JSON.parse(line) }) + '\n');
            }
} finally {
    server.kill();
}

// The table: the median of the repetitions, in milliseconds per operation.
const { readFileSync } = await import('node:fs');
const runs = readFileSync(output, 'utf8').trim().split('\n').map(line => JSON.parse(line));
const median = values => values.sort((a, b) => a - b)[values.length >> 1];
const format = ms => ms >= 100 ? ms.toFixed(0) : ms >= 1 ? ms.toFixed(2) : ms.toFixed(3);
console.log(`| case | ${libraries.join(' | ')} |`);
console.log(`|---|${libraries.map(() => '--:').join('|')}|`);
for (const caseName of cases) {
    const of = library => runs.filter(r => r.case === caseName && r.library === library);
    const cells = libraries.map(library => {
        const done = of(library).filter(r => r.ok);
        if (done.length === 0)
            return of(library).some(r => r.note !== 'unsupported') ? 'error' : '—';
        return format(median(done.map(r => r.medianMs)));
    });
    const results = new Set(runs.filter(r => r.case === caseName && r.ok && r.result !== undefined).map(r => String(r.result)));
    console.log(`| ${caseName}${results.size > 1 ? ' (results differ)' : ''} | ${cells.join(' | ')} |`);
}
for (const failed of runs.filter(r => !r.ok && r.note !== 'unsupported'))
    console.error(`${failed.case} ${failed.library}: ${failed.note}`);

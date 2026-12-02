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

// Lays out the npm package of the published WebAssembly host in a directory, ready for npm pack or npm publish:
// the JavaScript API, its types, the _framework directory without the precompressed copies the publish adds for
// web servers, the README and the license texts, and the package.json of this directory with the version.
// The version is the one GitVersion gave the build of SwarmSdk, the same as its NuGet package, unless given.
// Usage: node pack.mjs <publish directory>/wwwroot <output directory> [version]

import { cpSync, existsSync, mkdirSync, readFileSync, readdirSync, rmSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const repository = path.resolve(here, '../../..');
const [wwwroot, output, versionArgument] = process.argv.slice(2);
if (!wwwroot || !output) {
    console.error('Usage: node pack.mjs <publish directory>/wwwroot <output directory> [version]');
    process.exit(2);
}

const version = versionArgument ?? gitVersion();
if (!/^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$/.test(version))
    throw new Error(`Not a version npm accepts: ${version}`);

rmSync(output, { recursive: true, force: true });
mkdirSync(output, { recursive: true });

for (const file of ['swarm-sdk.js', 'swarm-sdk.d.ts'])
    cpSync(path.join(wwwroot, file), path.join(output, file));
const framework = path.join(wwwroot, '_framework');
if (!existsSync(path.join(framework, 'dotnet.js')))
    throw new Error(`No published host in ${framework}`);
cpSync(framework, path.join(output, '_framework'), {
    recursive: true,
    filter: source => !/\.(br|gz)$/.test(source),
});

cpSync(path.join(here, 'README.md'), path.join(output, 'README.md'));
for (const file of ['COPYING', 'COPYING.LESSER'])
    cpSync(path.join(repository, file), path.join(output, file));

const manifest = JSON.parse(readFileSync(path.join(here, 'package.json'), 'utf8'));
manifest.version = version;
writeFileSync(path.join(output, 'package.json'), JSON.stringify(manifest, null, 2) + '\n');

console.log(`${manifest.name}@${version}: ${readdirSync(path.join(output, '_framework')).length} framework files in ${output}`);

/** The semantic version GitVersion computed for the last build of SwarmSdk. */
function gitVersion() {
    const obj = path.join(repository, 'src', 'SwarmSdk', 'obj');
    const file = readdirSync(obj).filter(name => /^gitversion.*\.json$/.test(name)).sort().at(-1);
    if (!file)
        throw new Error(`No GitVersion output in ${obj}: build SwarmSdk first, or give the version`);
    return JSON.parse(readFileSync(path.join(obj, file), 'utf8')).SemVer;
}

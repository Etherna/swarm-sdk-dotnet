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

// The inputs shared by the benchmarks and the chunk server.

export const DownloadSize = 16 * 1024 * 1024;

/** Bytes from a xorshift generator: the same on every run, and no chunk repeating another. */
export function deterministicBytes(length, seed = 0x9e3779b9) {
    const bytes = new Uint8Array(length);
    let x = seed >>> 0;
    for (let i = 0; i < length; i++) {
        x ^= x << 13; x >>>= 0;
        x ^= x >>> 17;
        x ^= x << 5; x >>>= 0;
        bytes[i] = x & 255;
    }
    return bytes;
}

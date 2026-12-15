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

using Etherna.SwarmSdk.Models;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Etherna.SwarmSdk.Stores
{
    public sealed class LocalDirectoryChunkStoreTest : IDisposable
    {
        // Fields.
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory();

        // Dispose.
        public void Dispose() => directory.Delete(true);

        // Tests.
        [Fact]
        public async Task AddAsyncThrowsOnAChunkItCantWriteAndLeavesNoTemporaryFile()
        {
            // Setup.
            //a directory holds the name of the chunk file: the chunk is written, and can't take its name
            var chunk = BuildChunk();
            var chunkPath = Path.Combine(directory.FullName, chunk.Hash + LocalDirectoryChunkStore.CacFileExtension);
            Directory.CreateDirectory(chunkPath);
            var chunkStore = new LocalDirectoryChunkStore(directory.FullName);

            // Run.
            var thrown = await Record.ExceptionAsync(() => chunkStore.AddAsync(chunk));

            // Assert.
            //the failure of the file system, of the type the platform gives it
            Assert.True(thrown is IOException or UnauthorizedAccessException, $"Thrown: {thrown}");
            Assert.Equal([chunkPath], Directory.GetFileSystemEntries(directory.FullName));
        }

        [Fact]
        public async Task AddAsyncThrowsTheCancellationAndAddsNothing()
        {
            // Setup.
            var chunkStore = new LocalDirectoryChunkStore(directory.FullName);
            using var cancellationTokenSource = new CancellationTokenSource();
            await cancellationTokenSource.CancelAsync();

            // Run.
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => chunkStore.AddAsync(BuildChunk(), cancellationTokenSource.Token));

            // Assert.
            Assert.Empty(Directory.GetFileSystemEntries(directory.FullName));
        }

        [Fact]
        public async Task AddAsyncWritesTheChunkInItsFileAlone()
        {
            // Setup.
            var chunk = BuildChunk();
            var chunkPath = Path.Combine(directory.FullName, chunk.Hash + LocalDirectoryChunkStore.CacFileExtension);
            var chunkStore = new LocalDirectoryChunkStore(directory.FullName);

            // Run.
            var added = await chunkStore.AddAsync(chunk);
            var addedAgain = await chunkStore.AddAsync(chunk);

            // Assert.
            Assert.True(added);
            Assert.False(addedAgain);
            Assert.Equal([chunkPath], Directory.GetFileSystemEntries(directory.FullName));
            Assert.Equal(chunk.GetFullPayloadToByteArray(), await File.ReadAllBytesAsync(chunkPath));
        }

        // Helpers.
        private static SwarmCac BuildChunk()
        {
            byte[] spanData = [.. SwarmCac.LengthToSpan(42), .. new byte[42]];
            return new SwarmCac(new SwarmChunkBmt().Hash(spanData), spanData);
        }
    }
}

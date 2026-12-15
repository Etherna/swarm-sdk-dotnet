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
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Etherna.SwarmSdk.Stores
{
    /// <summary>
    /// Store chunks in a local directory
    /// </summary>
    [SuppressMessage("ReSharper", "EmptyGeneralCatchClause")]
    [SuppressMessage("Design", "CA1031:Do not catch general exception types")]
    public class LocalDirectoryChunkStore : ReadOnlyChunkStoreBase, IChunkStore
    {
        // Consts.
        public const string CacFileExtension = ".cac";
        public const string SocFileExtension = ".soc";
        public const string TmpFileExtension = ".tmp";
        
        // Constructor.
        public LocalDirectoryChunkStore(
            string directoryPath,
            bool createDirectory = false)
        {
            if (!Directory.Exists(directoryPath))
            {
                if (createDirectory)
                    Directory.CreateDirectory(directoryPath);
                else
                    throw new IOException($"Directory \"{directoryPath}\" doesn't exist");
            }

            DirectoryPath = directoryPath;
        }

        // Properties.
        public string DirectoryPath { get; }

        // Methods.
        /// <summary>
        /// Write a chunk in its file. The chunk is written in a temporary file of the directory, with the
        /// <see cref="TmpFileExtension"/>, which takes the name of the chunk with a rename: a write that fails
        /// leaves nothing, and a process that stops in the middle leaves at most the temporary file, never a
        /// partial file with the name of a chunk
        /// </summary>
        /// <param name="chunk">The chunk to write</param>
        /// <param name="cancellationToken">The cancellation token</param>
        /// <returns>True when the chunk has been written, false when its file was already there</returns>
        /// <exception cref="IOException">The file system failed to write the chunk</exception>
        /// <exception cref="UnauthorizedAccessException">The directory doesn't permit to write the chunk</exception>
        /// <exception cref="OperationCanceledException">The write has been cancelled</exception>
        public async Task<bool> AddAsync(SwarmChunk chunk, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(chunk);

            var chunkFileExtension = chunk switch
            {
                SwarmCac => CacFileExtension,
                SwarmSoc => SocFileExtension,
                _ => throw new InvalidOperationException(),
            };
            var chunkPath = Path.Combine(DirectoryPath, chunk.Hash + chunkFileExtension);
            
            if (File.Exists(chunkPath))
                return false;
            
            // The temporary file is in the directory of the store, so that its move is a rename, which the file
            // system does in one step. From another file system the move is a copy, and a copy that stops in the
            // middle leaves a truncated file with the name of the chunk.
            var tmpChunkPath = Path.Combine(DirectoryPath, Guid.NewGuid().ToString("N") + TmpFileExtension);

            try
            {
                //write tmp file, and complete writing.
                using (var fileStream = File.Create(tmpChunkPath))
                {
                    await fileStream.WriteAsync(chunk.GetFullPayload(), cancellationToken).ConfigureAwait(false);
                    await fileStream.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
                
                //rename it. This method prevent concurrent reading/writing 
                File.Move(tmpChunkPath, chunkPath, overwrite: true);
            }
            catch
            {
                // The chunk is not written: remove what is left of its temporary file, and let the failure out.
                try { File.Delete(tmpChunkPath); }
                catch { } //the failure to report is the one of the write
                throw;
            }
            
            return true;
        }
        
        public Task<IEnumerable<SwarmHash>> GetAllHashesAsync()
        {
            var cacFiles = Directory.GetFiles(DirectoryPath, '*' + CacFileExtension);
            var socFiles = Directory.GetFiles(DirectoryPath, '*' + SocFileExtension);
            var hashes = new HashSet<SwarmHash>();
            
            foreach (var file in cacFiles.Concat(socFiles))
            {
                try { hashes.Add(new SwarmHash(Path.GetFileNameWithoutExtension(file))); }
                catch { }
            }

            return Task.FromResult<IEnumerable<SwarmHash>>(hashes);
        }
        
        public override async Task<SwarmChunk> GetAsync(
            SwarmHash hash,
            CancellationToken cancellationToken = default)
        {
            // Try cac.
            var cacPath = Path.Combine(DirectoryPath, hash + CacFileExtension);
            if (File.Exists(cacPath))
            {
                var buffer = new byte[SwarmCac.SpanDataSize];
                var fileStream = File.OpenRead(cacPath);
                await using var stream = fileStream.ConfigureAwait(false);
                var readBytes = await fileStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);

                return new SwarmCac(hash, buffer.AsMemory()[..readBytes]);
            }
            
            // Try soc.
            var socPath = Path.Combine(DirectoryPath, hash + SocFileExtension);
            if (File.Exists(socPath))
            {
                var buffer = new byte[SwarmSoc.MaxSocSize];
                var fileStream = File.OpenRead(socPath);
                await using var stream = fileStream.ConfigureAwait(false);
                var readBytes = await fileStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);

                return SwarmSoc.BuildFromBytes(hash, buffer.AsMemory()[..readBytes], new SwarmChunkBmt());
            }

            throw new KeyNotFoundException($"Chunk {hash} doesn't exist");
        }

        public override Task<bool> HasChunkAsync(SwarmHash hash, CancellationToken cancellationToken = default) =>
            Task.FromResult(File.Exists(Path.Combine(DirectoryPath, hash + CacFileExtension)) ||
                            File.Exists(Path.Combine(DirectoryPath, hash + SocFileExtension)));
        
        public Task<bool> RemoveAsync(SwarmHash hash, CancellationToken cancellationToken = default)
        {
            // Try cac.
            var cacPath = Path.Combine(DirectoryPath, hash + CacFileExtension);
            if (File.Exists(cacPath))
            {
                File.Delete(cacPath);
                return Task.FromResult(true);
            }
            
            // Try soc.
            var socPath = Path.Combine(DirectoryPath, hash + SocFileExtension);
            if (File.Exists(socPath))
            {
                File.Delete(socPath);
                return Task.FromResult(true);
            }
            
            return Task.FromResult(false);
        }
    }
}
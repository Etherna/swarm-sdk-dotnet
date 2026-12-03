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

using Etherna.SwarmSdk.Hashing;
using System;
using System.Collections.Generic;
using Xunit;

namespace Etherna.SwarmSdk.Models
{
    public class SwarmChunkBmtTest
    {
        // Classes.
        public class HashTestElement(string name, byte[] data)
        {
            public string Name { get; } = name;
            public byte[] Data { get; } = data;

            public override string ToString() => Name;
        }

        // Data.
        public static TheoryData<HashTestElement> HashTests
        {
            get
            {
                var tests = new TheoryData<HashTestElement>
                {
                    new("empty", []),
                    new("one byte", [42]),
                    new("one zero byte", [0]),
                    new("all zeros, full chunk", new byte[SwarmCac.DataSize]),
                    new("full chunk", BuildData(SwarmCac.DataSize, SwarmCac.DataSize)),
                    new("1 KB", BuildData(1024, 1024)),
                };

                // The last non zero byte at the edges of a segment, and of the subtrees above it.
                foreach (var lastNonZero in new[] { 31, 32, 63, 64, 127, 128, 1023, 1024, 2047, 2048, 4094, 4095 })
                    tests.Add(new($"last non zero at {lastNonZero}, full chunk",
                        BuildData(SwarmCac.DataSize, lastNonZero + 1)));

                // Zeros in the middle of the data, before its last non zero byte.
                var holed = BuildData(SwarmCac.DataSize, SwarmCac.DataSize);
                holed.AsSpan(256, 2048).Clear();
                tests.Add(new("zeros in the middle", holed));

                // Data shorter than a chunk ending with zeros.
                tests.Add(new("trailing zeros, 1 KB", BuildData(1024, 100)));

                return tests;
            }
        }

        // Tests.
        [Theory, MemberData(nameof(HashTests))]
        public void HashIsTheBmtOfTheDataPaddedWithZeros(HashTestElement test)
        {
            // Setup.
            var bmt = new SwarmChunkBmt();
            var span = new byte[SwarmCac.SpanSize];
            SwarmCac.WriteSpan((ulong)test.Data.Length, span);

            // Run.
            var hash = bmt.Hash(span, test.Data);

            // Assert.
            Assert.Equal(new SwarmHash(ComputeFullBmt(span, test.Data)), hash);
        }

        /// A cleared tree gives its nodes back to a pool, which the next hash writes again: a short content
        /// after a long one, and back, still hashes as a fresh tree would
        [Fact]
        public void HashesInARowWithTheSameBmtAreTheBmtOfEachData()
        {
            // Setup.
            var bmt = new SwarmChunkBmt();
            var contents = new[]
            {
                BuildData(SwarmCac.DataSize, 64),
                BuildData(SwarmCac.DataSize, SwarmCac.DataSize),
                BuildData(1024, 100),
                [],
                BuildData(SwarmCac.DataSize, SwarmCac.DataSize),
                BuildData(SwarmCac.DataSize, 64),
            };

            foreach (var data in contents)
            {
                var span = new byte[SwarmCac.SpanSize];
                SwarmCac.WriteSpan((ulong)data.Length, span);

                // Run.
                bmt.Clear();
                var hash = bmt.Hash(span, data);

                // Assert.
                Assert.Equal(new SwarmHash(ComputeFullBmt(span, data)), hash);
            }
        }

        // Helpers.
        /// <summary>
        /// Data of a length whose bytes are non zero up to a count, and zeros after it.
        /// </summary>
        private static byte[] BuildData(int length, int nonZeroBytes)
        {
            var data = new byte[length];
            for (var i = 0; i < nonZeroBytes; i++)
                data[i] = (byte)(i % 255 + 1);
            return data;
        }

        /// <summary>
        /// The BMT hash hashing every node of the tree, zero subtrees included.
        /// </summary>
        private static byte[] ComputeFullBmt(byte[] span, byte[] data)
        {
            var hasher = new Hasher();
            var padded = new byte[SwarmCac.DataSize];
            data.CopyTo(padded, 0);

            var nodes = new List<byte[]>();
            for (var i = 0; i < SwarmChunkBmt.SegmentsCount; i++)
                nodes.Add(padded.AsSpan(i * SwarmChunkBmt.SegmentSize, SwarmChunkBmt.SegmentSize).ToArray());
            while (nodes.Count > 1)
            {
                var parents = new List<byte[]>();
                for (var i = 0; i < nodes.Count; i += 2)
                    parents.Add(hasher.ComputeHash([nodes[i], nodes[i + 1]]));
                nodes = parents;
            }
            return hasher.ComputeHash([span, nodes[0]]);
        }
    }
}

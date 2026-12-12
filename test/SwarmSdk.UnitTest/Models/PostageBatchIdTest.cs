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

using System;
using System.Linq;
using Xunit;

namespace Etherna.SwarmSdk.Models
{
    public class PostageBatchIdTest
    {
        // Consts.
        private static readonly PostageBatchId First = "0000000000000000000000000000000000000000000000000000000000000001";
        private static readonly PostageBatchId Second = "000000000000000000000000000000000000000000000000000000000000000a";
        private static readonly PostageBatchId Third = "0a00000000000000000000000000000000000000000000000000000000000000";

        // Tests.
        [Fact]
        public void ComparisonIsByIdBytes()
        {
            Assert.True(First.CompareTo(Second) < 0);
            Assert.True(Second.CompareTo(First) > 0);
            Assert.Equal(0, First.CompareTo(new PostageBatchId("0000000000000000000000000000000000000000000000000000000000000001")));
            Assert.True(First < Second);
            Assert.True(First <= Second);
            Assert.True(Third > Second);
            Assert.True(Third >= Second);
        }

        [Fact]
        public void ComparisonAgreesWithTheOrderOfTheHexStrings()
        {
            //a store holding the ids as their strings orders them the same way: a digit sorts before a letter
            PostageBatchId[] ids = [Third, Second, First, "f000000000000000000000000000000000000000000000000000000000000000"];

            Assert.Equal(
                ids.Select(id => id.ToString()).OrderBy(id => id, StringComparer.Ordinal),
                ids.Order().Select(id => id.ToString()));
        }

        [Fact]
        public void OrderingByIdUsesTheDefaultComparer()
        {
            //a PostageBatchId key compiles without IComparable, and the sort threw at runtime without it
            var ordered = new[] { Third, First, Second }.OrderBy(id => id).ToArray();

            Assert.Equal([First, Second, Third], ordered);
        }
    }
}

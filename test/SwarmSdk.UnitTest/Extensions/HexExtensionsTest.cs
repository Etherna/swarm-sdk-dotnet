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
using Xunit;

namespace Etherna.SwarmSdk.Extensions
{
    public class HexExtensionsTest
    {
        // Tests.
        /// <summary>
        /// A string with an odd number of digits is the hex of no bytes: completed with a digit, it would give its
        /// caller the bytes of another string
        /// </summary>
        [Theory]
        [InlineData("f")]
        [InlineData("0xf")]
        [InlineData("abc")]
        [InlineData("0xabc")]
        public void HexToByteArrayRefusesAnOddNumberOfDigits(string value)
        {
            // Run & Assert.
            Assert.Throws<FormatException>(() => value.HexToByteArray());
        }
    }
}

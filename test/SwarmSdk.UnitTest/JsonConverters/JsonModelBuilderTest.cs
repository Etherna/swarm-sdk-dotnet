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
using System.Text.Json;
using Xunit;

namespace Etherna.SwarmSdk.JsonConverters
{
    /// <summary>
    /// Every converter building its model from a string refuses a malformed one as a serializer expects, through each
    /// of its reads: who deserializes a document handles a wrong one by catching <see cref="JsonException"/>, and
    /// finds in it where the wrong value is
    /// </summary>
    public class JsonModelBuilderTest
    {
        // Data.
        public static TheoryData<Type, string> MalformedPropertyNames
        {
            get
            {
                var data = new TheoryData<Type, string>();
                foreach (var modelType in new[]
                         {
                             typeof(EncryptionKey256),
                             typeof(EthAddress),
                             typeof(EthTxHash),
                             typeof(PostageBatchId),
                             typeof(SwarmAddress),
                             typeof(SwarmFeedTopic),
                             typeof(SwarmHash),
                             typeof(SwarmOverlayAddress),
                             typeof(SwarmReference),
                             typeof(SwarmSocIdentifier)
                         })
                    data.Add(modelType, "wrong");
                return data;
            }
        }

        public static TheoryData<Type, string> MalformedStrings
        {
            get
            {
                var data = new TheoryData<Type, string>();
                foreach (var modelType in new[]
                         {
                             typeof(BzzValue),
                             typeof(EncryptionKey256),
                             typeof(EthAddress),
                             typeof(EthTxHash),
                             typeof(PostageBatchId),
                             typeof(PostageStamp),
                             typeof(SwarmAddress),
                             typeof(SwarmFeedTopic),
                             typeof(SwarmHash),
                             typeof(SwarmOverlayAddress),
                             typeof(SwarmReference),
                             typeof(SwarmSocIdentifier),
                             typeof(SwarmSocSignature),
                             typeof(XDaiValue)
                         })
                foreach (var value in new[] { "", "wrong" })
                    data.Add(modelType, value);

                //an amount above the range of a decimal
                data.Add(typeof(BzzValue), new string('9', 40));
                data.Add(typeof(XDaiValue), new string('9', 40));
                return data;
            }
        }

        // Tests.
        [Theory]
        [MemberData(nameof(MalformedPropertyNames))]
        public void AMalformedPropertyNameIsRefusedWithAJsonException(Type modelType, string propertyName)
        {
            // Setup.
            var documentType = typeof(Dictionary<,>).MakeGenericType(modelType, typeof(int));
            var json = $$"""{"{{propertyName}}":0}""";
            var path = $"$.{propertyName}";

            // Run.
            var exception = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(json, documentType));

            // Assert.
            Assert.NotNull(exception.InnerException);
            Assert.Equal(path, exception.Path);
            Assert.Contains(path, exception.Message, StringComparison.Ordinal);
        }

        [Theory]
        [MemberData(nameof(MalformedStrings))]
        public void AMalformedStringIsRefusedWithAJsonException(Type modelType, string value)
        {
            // Setup.
            var documentType = typeof(Dictionary<,>).MakeGenericType(typeof(string), modelType);
            var json = $$"""{"value":"{{value}}"}""";
            const string path = "$.value";

            // Run.
            var exception = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(json, documentType));

            // Assert.
            Assert.NotNull(exception.InnerException);
            Assert.Equal(path, exception.Path);
            Assert.Contains(path, exception.Message, StringComparison.Ordinal);
        }
    }
}

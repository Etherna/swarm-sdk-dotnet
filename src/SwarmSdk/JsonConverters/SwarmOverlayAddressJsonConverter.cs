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
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Etherna.SwarmSdk.JsonConverters
{
    public sealed class SwarmOverlayAddressJsonConverter : JsonConverter<SwarmOverlayAddress>
    {
        public override SwarmOverlayAddress Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String)
                throw new JsonException();

            return JsonModelBuilder.Build(reader.GetString()!, SwarmOverlayAddress.FromString);
        }

        public override SwarmOverlayAddress ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.PropertyName)
                throw new JsonException();

            return JsonModelBuilder.Build(reader.GetString()!, SwarmOverlayAddress.FromString);
        }

        public override void Write(Utf8JsonWriter writer, SwarmOverlayAddress value, JsonSerializerOptions options)
        {
            ArgumentNullException.ThrowIfNull(writer);
            
            writer.WriteStringValue(value.ToString());
        }

        public override void WriteAsPropertyName(Utf8JsonWriter writer, SwarmOverlayAddress value, JsonSerializerOptions options)
        {
            ArgumentNullException.ThrowIfNull(writer);
            
            writer.WritePropertyName(value.ToString());
        }
    }
}
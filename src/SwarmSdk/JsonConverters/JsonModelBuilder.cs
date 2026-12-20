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
using System.Text.Json;

namespace Etherna.SwarmSdk.JsonConverters
{
    /// <summary>
    /// Builds for the converters the model of a value read in a JSON document, refusing a value the model doesn't
    /// accept as a serializer expects
    /// </summary>
    internal static class JsonModelBuilder
    {
        // Static methods.
        /// <summary>
        /// Build a model from a value read in a JSON document. A value its builder refuses, with an
        /// <see cref="ArgumentException"/>, a <see cref="FormatException"/> or an <see cref="OverflowException"/>,
        /// is refused with a <see cref="JsonException"/> carrying that exception as its inner one. It is given no
        /// message: the serializer then writes its own, with the path of the value in the document.
        /// </summary>
        /// <param name="value">The value read in the document</param>
        /// <param name="builder">The builder of the model from the value</param>
        /// <returns>The model built</returns>
        public static TModel Build<TValue, TModel>(TValue value, Func<TValue, TModel> builder)
        {
            try
            {
                return builder(value);
            }
            catch (Exception e) when (e is ArgumentException or FormatException or OverflowException)
            {
                throw new JsonException(null, e);
            }
        }
    }
}

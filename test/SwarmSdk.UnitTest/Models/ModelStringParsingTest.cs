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
using System.Collections.Generic;
using System.ComponentModel;
using Xunit;

namespace Etherna.SwarmSdk.Models
{
    /// <summary>
    /// Every model parsing a string refuses one with the exceptions <see cref="IParsable{TSelf}"/> documents, the
    /// same on each way of parsing it: who parses a string coming from outside catches one set of exceptions for
    /// every model, and ASP.NET Core names the value a <see cref="TypeConverter"/> refuses only for those
    /// </summary>
    public class ModelStringParsingTest
    {
        // Consts.
        private const string ConstructorWay = "constructor";
        private const string FromStringWay = "FromString";
        private const string ImplicitConversionWay = "implicit conversion";
        private const string IsValidWay = "IsValid";
        private const string ParseWay = "Parse";
        private const string TryParseWay = "TryParse";
        private const string TypeConverterWay = "TypeConverter";

        // Fields.
        /// <summary>
        /// The lengths in bytes a hex string can have for each model parsing one
        /// </summary>
        private static readonly Dictionary<Type, int[]> HexSizes = new()
        {
            [typeof(EncryptionKey256)] = [EncryptionKey256.KeySize],
            [typeof(EthAddress)] = [EthAddress.AddressSize],
            [typeof(EthPrivateKey)] = [EthPrivateKey.KeySize],
            [typeof(EthTxHash)] = [EthTxHash.HashSize],
            [typeof(PostageBatchId)] = [PostageBatchId.BatchIdSize],
            [typeof(PostageStamp)] = [PostageStamp.StampSize],
            [typeof(SwarmAddress)] = [SwarmReference.PlainSize, SwarmReference.EncryptedSize],
            [typeof(SwarmFeedTopic)] = [SwarmFeedTopic.TopicSize],
            [typeof(SwarmHash)] = [SwarmHash.HashSize],
            [typeof(SwarmOverlayAddress)] = [SwarmOverlayAddress.AddressSize],
            [typeof(SwarmReference)] = [SwarmReference.PlainSize, SwarmReference.EncryptedSize],
            [typeof(SwarmSocIdentifier)] = [SwarmSocIdentifier.IdentifierSize],
            [typeof(SwarmSocSignature)] = [SwarmSocSignature.SignatureSize]
        };

        private static readonly Dictionary<Type, Dictionary<string, Func<string, object>>> Parsers = new()
        {
            [typeof(BzzValue)] = BuildParsers(BzzValue.FromString),
            [typeof(EncryptionKey256)] = BuildParsers(
                EncryptionKey256.FromString, value => new(value), value => (EncryptionKey256)value),
            [typeof(EthAddress)] = BuildParsers(
                EthAddress.FromString, value => new(value), value => (EthAddress)value),
            [typeof(EthPrivateKey)] = new() { [ConstructorWay] = value => new EthPrivateKey(value) },
            [typeof(EthTxHash)] = BuildParsers(
                EthTxHash.FromString, value => new(value), value => (EthTxHash)value),
            [typeof(PostageBatchId)] = BuildParsers(
                PostageBatchId.FromString, value => new(value), value => (PostageBatchId)value),
            [typeof(PostageStamp)] = BuildParsers(PostageStamp.FromString),
            [typeof(SwarmAddress)] = BuildParsers(
                SwarmAddress.FromString, value => new(value), value => (SwarmAddress)value),
            [typeof(SwarmFeedTopic)] = BuildParsers(
                SwarmFeedTopic.FromString, value => new(value), value => (SwarmFeedTopic)value),
            [typeof(SwarmHash)] = BuildParsers(
                SwarmHash.FromString, value => new(value), value => (SwarmHash)value),
            [typeof(SwarmOverlayAddress)] = BuildParsers(
                SwarmOverlayAddress.FromString, value => new(value), value => (SwarmOverlayAddress)value),
            [typeof(SwarmReference)] = BuildParsers(
                SwarmReference.FromString, value => new(value), value => (SwarmReference)value),
            [typeof(SwarmSocIdentifier)] = BuildParsers(
                SwarmSocIdentifier.FromString, value => new(value), value => (SwarmSocIdentifier)value),
            [typeof(SwarmSocSignature)] = BuildParsers(
                SwarmSocSignature.FromString, value => new(value), value => (SwarmSocSignature)value),
            [typeof(XDaiValue)] = BuildParsers(XDaiValue.FromString)
        };

        private static readonly Dictionary<Type, Dictionary<string, Func<string, bool>>> Validators = new()
        {
            [typeof(EncryptionKey256)] = BuildValidators<EncryptionKey256>(EncryptionKey256.IsValidKey),
            [typeof(EthAddress)] = BuildValidators<EthAddress>(EthAddress.IsValidAddress),
            [typeof(EthTxHash)] = BuildValidators<EthTxHash>(EthTxHash.IsValidHash),
            [typeof(PostageBatchId)] = BuildValidators<PostageBatchId>(),
            [typeof(PostageStamp)] = BuildValidators<PostageStamp>(),
            [typeof(SwarmAddress)] = BuildValidators<SwarmAddress>(),
            [typeof(SwarmFeedTopic)] = BuildValidators<SwarmFeedTopic>(SwarmFeedTopic.IsValidTopic),
            [typeof(SwarmHash)] = BuildValidators<SwarmHash>(SwarmHash.IsValidHash),
            [typeof(SwarmOverlayAddress)] = BuildValidators<SwarmOverlayAddress>(SwarmOverlayAddress.IsValidAddress),
            [typeof(SwarmReference)] = BuildValidators<SwarmReference>(SwarmReference.IsValidReference),
            [typeof(SwarmSocIdentifier)] = BuildValidators<SwarmSocIdentifier>(SwarmSocIdentifier.IsValidIdentifier),
            [typeof(SwarmSocSignature)] = BuildValidators<SwarmSocSignature>(SwarmSocSignature.IsValidSignature)
        };

        // Data.
        public static TheoryData<Type, string> AmountParsers
        {
            get
            {
                var data = new TheoryData<Type, string>();
                foreach (var modelType in new[] { typeof(BzzValue), typeof(XDaiValue) })
                foreach (var way in Parsers[modelType].Keys)
                    data.Add(modelType, way);
                return data;
            }
        }

        public static TheoryData<Type, string, string> HexStringsWithADigitMissingByParser =>
            BuildHexStringsWithADigitMissing(Parsers);

        public static TheoryData<Type, string, string> HexStringsWithADigitMissingByValidator =>
            BuildHexStringsWithADigitMissing(Validators);

        public static TheoryData<Type, string, string> MalformedStrings
        {
            get
            {
                var data = new TheoryData<Type, string, string>();
                foreach (var (modelType, parsers) in Parsers)
                foreach (var way in parsers.Keys)
                foreach (var value in new[]
                         {
                             "", //of no length
                             "wrong", //not hex, nor a number
                             "abcd" //hex of a length no model has, and not a number
                         })
                    data.Add(modelType, way, value);
                return data;
            }
        }

        public static TheoryData<Type, string> NullableParsers
        {
            get
            {
                var data = new TheoryData<Type, string>();
                foreach (var (modelType, parsers) in Parsers)
                foreach (var way in parsers.Keys)
                    if (way != TypeConverterWay) //it converts no null
                        data.Add(modelType, way);
                return data;
            }
        }

        // Tests.
        /// <summary>
        /// A hex string with a digit less than a model has is no string of the model: completed with a digit to an even
        /// number of them it has the length of the model, and it would be read as another value
        /// </summary>
        [Theory]
        [MemberData(nameof(HexStringsWithADigitMissingByValidator))]
        public void AHexStringWithADigitMissingIsNotValid(Type modelType, string way, string value)
        {
            // Run & Assert.
            Assert.False(Validators[modelType][way](value));
        }

        [Theory]
        [MemberData(nameof(HexStringsWithADigitMissingByParser))]
        public void AHexStringWithADigitMissingIsRefusedWithAFormatException(Type modelType, string way, string value)
        {
            // Run & Assert.
            Assert.Throws<FormatException>(() => Parsers[modelType][way](value));
        }

        [Theory]
        [MemberData(nameof(MalformedStrings))]
        public void AMalformedStringIsRefusedWithAFormatException(Type modelType, string way, string value)
        {
            // Run & Assert.
            Assert.Throws<FormatException>(() => Parsers[modelType][way](value));
        }

        [Theory]
        [MemberData(nameof(AmountParsers))]
        public void AnAmountOutOfRangeIsRefusedWithAnOverflowException(Type modelType, string way)
        {
            // Setup.
            var value = new string('9', 40); //above the range of a decimal

            // Run & Assert.
            Assert.Throws<OverflowException>(() => Parsers[modelType][way](value));
        }

        [Theory]
        [MemberData(nameof(NullableParsers))]
        public void ANullStringIsRefusedWithAnArgumentNullException(Type modelType, string way)
        {
            // Run & Assert.
            Assert.Throws<ArgumentNullException>(() => Parsers[modelType][way](null!));
        }

        // Helpers.
        /// <summary>
        /// For each model parsing a hex string and each of its given ways, the string of each length of the model with
        /// a digit missing
        /// </summary>
        private static TheoryData<Type, string, string> BuildHexStringsWithADigitMissing<TWay>(
            Dictionary<Type, Dictionary<string, TWay>> ways)
        {
            var data = new TheoryData<Type, string, string>();
            foreach (var (modelType, modelWays) in ways)
            foreach (var way in modelWays.Keys)
            foreach (var size in HexSizes.GetValueOrDefault(modelType, []))
                data.Add(modelType, way, new string('a', size * 2 - 1));
            return data;
        }

        /// <summary>
        /// The ways a model parses a string, by name: the ones every parsable model has, and its constructor and
        /// implicit conversion from a string when it has them
        /// </summary>
        private static Dictionary<string, Func<string, object>> BuildParsers<TModel>(
            Func<string, TModel> fromString,
            Func<string, TModel>? constructor = null,
            Func<string, TModel>? implicitConversion = null)
            where TModel : struct, IParsable<TModel>
        {
            var parsers = new Dictionary<string, Func<string, object>>
            {
                [FromStringWay] = value => fromString(value),
                [ParseWay] = value => TModel.Parse(value, null),
                [TypeConverterWay] = value =>
                    TypeDescriptor.GetConverter(typeof(TModel)).ConvertFromInvariantString(value)!
            };
            if (constructor is not null)
                parsers[ConstructorWay] = value => constructor(value);
            if (implicitConversion is not null)
                parsers[ImplicitConversionWay] = value => implicitConversion(value);

            return parsers;
        }

        /// <summary>
        /// The ways a model tells whether a string is one of its own without throwing, by name: the one every
        /// parsable model has, and its check of a string when it has one
        /// </summary>
        private static Dictionary<string, Func<string, bool>> BuildValidators<TModel>(
            Func<string, bool>? isValid = null)
            where TModel : struct, IParsable<TModel>
        {
            var validators = new Dictionary<string, Func<string, bool>>
            {
                [TryParseWay] = value => TModel.TryParse(value, null, out _)
            };
            if (isValid is not null)
                validators[IsValidWay] = isValid;

            return validators;
        }
    }
}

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
using System.Numerics;
using Xunit;

namespace Etherna.SwarmSdk.Hashing.Signer
{
    public class Secp256k1Test
    {
        // Consts.
        private const string CurveOrder = "fffffffffffffffffffffffffffffffebaaedce6af48a03bbfd25e8cd0364141";
        private const string OneKeyDigest = "0000000000000000000000000000000000000000000000000000000000000000";
        private const string OneKeyPublicKey =
            "79be667ef9dcbbac55a06295ce870b07029bfcdb2dce28d959f2815b16f81798483ada7726a3c4655da4fbfc0e1108a8fd17b448a68554199c47d08ffb10d4b8";
        private const string OneKeySignature =
            "23a42ca5616ee730ff3735890c32fc7b9491a9f633faca9434797f2c845f5abf4d9ba23bd7edb8577acebaa3644dc5a4995296db420522bb40060f1693c33c9b1c";

        // Tests.
        /// <summary>
        /// Keys, digests and their public keys and signatures, as the BouncyCastle implementation of the SDK gave them:
        /// keccak256("key i") and keccak256("digest i"), then the keys 1 and n - 1. Both recovery ids are among them.
        /// </summary>
        [Theory]
        [InlineData("352aab6414141a672b67d2266c9c7e5b6f04899e4b3c01da933023e5a6778bb7", "83e437bac3ea937b2535b5a24fe8f6efc49e46e2c3923cb8999ca6b229956612", "48348f874d4319d2ce2d29d8fdbf54a790ee1257a36323b64af96faa522168ceeefcd2e87e2ae45a874857a160e9bffc7e1b16b0dc4f3f67001418d6b910877c", "e43954172c58ad33f9602ebe61f0db24c23a838a6e0da55bab24635f7db5955f5bd6ed64f4345fc343bf798472addb475bc586d26df098ea384fad14e379354d1c")]
        [InlineData("9614b76d7f30987716c0b26afb7fe20349c53db86f913f0ee06871f5ff3bd19f", "58377c0fcfe927f7fdfff8bb42bca9eda671f0a7324295c0273eb0be68816f99", "8bb6369964564747cd6f465aaeff06388921c6b53c292cee38cf0ba2e75a6c669a6a3fc537282fcd574beeb3c16c5d3f5ed64dd0c5e8d008d583dd8478ad19a9", "68efedf4d90d3a5e53be38708d31fbf7d32198e9d76020bb30bbbae6a5972eba7926846867377776a6e71d606e9b1cd07d9e6f9197ae35bf31cee83ca3f8f7be1b")]
        [InlineData("6c094134d91bf41d25f833c3d2b18ab80da12ca3a07a4aeda1d789a5276cfd57", "6e8c65eac75f145a1d60f11850587b1a2c6ebd3f5a5c8094bd54d40540e9ac4b", "7a4ecb61b1965d6370080bdb6fbd1fc1599d039ed2472a928e513a849c6d0b56e5874c5bcf62cbde84320388771c8e64df820880b5c763f8ca63dd322936339d", "e4963d44c22546437939f487329adfdfffacf81f7029065827f63bab0a9bc134654a17bdac6bcfc82479adcc0ec053e7ea349950fac2f958a7e1676097d60ee81c")]
        [InlineData("f808d70c72e166fb4bb063e8192e5fa03403843b01a702f2af5dd3298ce0473b", "bc6065442f87b62d7d686e957e6f76bcf6a67c59a0aafe8450d29059a736a175", "c3490a9f2eb412a4421a08abab866bf213c40283a5f76a1a71f55766a55a735262f86eb23b650c49b2cdddf4e71f5a3c4731bdcb9cc78a4e61692942c6294e9f", "50415d098f5f7cbb4434c18c8d238c6c1dcdf3d4e655a1eaf9875ac3410004af6383eb0a789ce36d582809c787a7f47328d0fbc53bf46b123f46b0aaaa6d5ef91b")]
        [InlineData("e5449662910de88953d166aaffe76af78ccedcfef62f84eda2e85bdb86978dce", "9463439adcfd31863f7f47e2dd6bc1ca3ba1badfd1d06df33cbcc5faea0cbe0f", "44591f3e6063a0f9251e997056bd28d693b02b4c59c3a3aa798cd73d0ba7927d3890c4b90736d9d3fe908300f0ca6c3a6604dea8a86d387a246d804fb9dc0359", "4b5180768e9e52a27442114a4530bef3210d5fd9e0d9cc7e074b54abdbb5941701b343340b4e10dba9f7d185566d0ae91dec50e7b2fdeac58339a8089d1933b41c")]
        [InlineData("2b14c16d552a8486e4f12a38af24544c9d43af3f19b32b590f15d6b35a0c116b", "37ed5a1c754b1239f4e2b8cd790e3d5535d36d8dedc1cbc06c6d1b5599bad873", "9c9d8697c9b266ca1beaa7454da33406e45fe446de9950c9fd6a98600b1ef6bd84cdfab132e060d28c44d0d7fb8eb0cf069c9deb5638da1ce3fdad10f14e0a42", "0f100b8364c55a9410ae34fb164abaa56cf5a758b0bf4ca2cbb75f55cf3b24351f673a5173bf445b7783ca40ccb62407dde94f092af1ebf7932f76649bbec77d1b")]
        [InlineData("62934a0185af19d1b08712944f2aa0438151807b2230f315861ebd4dd4190c81", "548696635da751d702eb4ee16de86f35f8b7615fc7a04f5a91a636079ca328d1", "04d7e601e7b38bfd244bfb525a79e0a82b04cb023aac4c27badebf426680db876b93334606313a45a65431557b9e01726c2ae3bc17ca4beb3428a48037cee1ee", "f3a8b3ffba34b1693b66a75a1a120251599e3e2f0fccd6c091fcbce0aa4d3f53147098dd5e6369380f69452d4a8e7500e4c93cff45ca367ad49e46e07d2e411f1c")]
        [InlineData("5923956ab7dddaae10e9ff70f538a6de018324e93b9aba6d89855bd80824c244", "f81c55ac4fe8875217ed00d1278754ba633dc16ae380f7b34fdb795186272b34", "f3df9b75a880f086d45ac8cdc850ad168f80534d27f4b71add8f6e85a81afdebedf13ef2917957522c9d4291359dba7a713ff61a46b392ddc3adc97d410a503a", "c89bdb79116c658bbdcefb3c6fc56254906c396aeeff294d1cd04b5c1a17c04a1524211d376d2fc716e1543bf18bdcc27f96c4b0d3b91284931d5220c29209d41c")]
        [InlineData("0000000000000000000000000000000000000000000000000000000000000001", OneKeyDigest, OneKeyPublicKey, OneKeySignature)]
        [InlineData("fffffffffffffffffffffffffffffffebaaedce6af48a03bbfd25e8cd0364140", "0000000000000000000000000000000000000000000000000000000000000000", "79be667ef9dcbbac55a06295ce870b07029bfcdb2dce28d959f2815b16f81798b7c52588d95c3b9aa25b0403f1eef75702e84bb7597aabe663b82f6f04ef2777", "1e82e46c22a699170eeac2f94ba0cb32cfa470168cca050e2787c61fb5d2ba0258cae02c463aedd9b013494b09811cc673178f7f0a5ef51049472b34ff1881a01c")]
        public void SignDeriveAndRecoverGiveTheReferenceValues(
            string privateKey, string digest, string publicKey, string signature)
        {
            var privateKeyBytes = Convert.FromHexString(privateKey);
            var digestBytes = Convert.FromHexString(digest);

            Assert.Equal(publicKey, Convert.ToHexStringLower(Secp256k1.GetPublicKey(privateKeyBytes)));
            Assert.Equal(signature, Convert.ToHexStringLower(Secp256k1.Sign(digestBytes, privateKeyBytes)));
            Assert.Equal(publicKey, Convert.ToHexStringLower(
                Secp256k1.RecoverPublicKey(digestBytes, Convert.FromHexString(signature))));
        }

        [Fact]
        public void RecoverAcceptsAHighS()
        {
            //n - s with the other recovery id is the same signature
            var signature = Convert.FromHexString(OneKeySignature);
            var order = new BigInteger(Convert.FromHexString(CurveOrder), true, true);
            var s = new BigInteger(signature.AsSpan(32, 32), true, true);
            var highS = (order - s).ToByteArray(true, true);
            signature.AsSpan(32, 32).Clear();
            highS.CopyTo(signature, 64 - highS.Length);
            signature[64] = (byte)(signature[64] == 27 ? 28 : 27);

            var publicKey = Secp256k1.RecoverPublicKey(Convert.FromHexString(OneKeyDigest), signature);

            Assert.Equal(OneKeyPublicKey, Convert.ToHexStringLower(publicKey));
        }

        /// <summary>
        /// With a recovery id of 2, the x of R is r + n: it is a point of the curve for an r below p - n. The public key is
        /// the one the BouncyCastle implementation of the SDK recovered.
        /// </summary>
        [Fact]
        public void RecoverTakesRPlusTheCurveOrderWithARecoveryIdOf2()
        {
            var digest = Convert.FromHexString("da71aa4fec12f30942080b20032fd1ecf38daec205dcb5d029df8143ce3167ab");
            var signature = Convert.FromHexString(
                "0000000000000000000000000000000000252ce3b0140bfdbcda250d91af3b1121602de5972e0a4e67a1b0a177bd9e6b408797a80483fadf119ae6077f187b631d");

            var publicKey = Secp256k1.RecoverPublicKey(digest, signature);

            Assert.Equal(
                "217a19b86995419cfeca373d5186d628adc99901c96e0e3aab6ebf1f4e1806da0cefb70e1cf3f68b5dd185e95f8641b7c33822b3578a4ba0911051abde462e35",
                Convert.ToHexStringLower(publicKey));
        }

        [Theory]
        [InlineData("r of 0", 0,"0000000000000000000000000000000000000000000000000000000000000000")]
        [InlineData("s of 0", 32, "0000000000000000000000000000000000000000000000000000000000000000")]
        [InlineData("r of n", 0, CurveOrder)]
        [InlineData("s of n", 32, CurveOrder)]
        [InlineData("r above the field prime", 0, "ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff")]
        [InlineData("r with no point of the curve", 0, "0000000000000000000000000000000000000000000000000000000000000005")]
        [InlineData("recovery id 2, r + n above the field prime", 64, "1d")]
        [InlineData("recovery id below 0", 64, "1a")]
        [InlineData("recovery id above 3", 64, "1f")]
        public void RecoverRejectsASignatureThatRecoversNoKey(string _, int offset, string bytes)
        {
            var signature = Convert.FromHexString(OneKeySignature);
            Convert.FromHexString(bytes).CopyTo(signature, offset);

            Assert.Throws<ArgumentException>(
                () => Secp256k1.RecoverPublicKey(Convert.FromHexString(OneKeyDigest), signature));
        }

        [Theory]
        [InlineData("0000000000000000000000000000000000000000000000000000000000000000")]
        [InlineData(CurveOrder)]
        [InlineData("ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff")]
        public void APrivateKeyOutOfTheCurveOrderIsRejected(string privateKey)
        {
            var privateKeyBytes = Convert.FromHexString(privateKey);

            Assert.Throws<ArgumentOutOfRangeException>(() => Secp256k1.GetPublicKey(privateKeyBytes));
            Assert.Throws<ArgumentOutOfRangeException>(() => Secp256k1.Sign(new byte[32], privateKeyBytes));
        }
    }
}

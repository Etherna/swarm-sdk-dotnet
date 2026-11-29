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

using Etherna.SwarmSdk.Extensions;
using NBitcoin.Secp256k1;
using System;
using System.Globalization;
using System.Text;

namespace Etherna.SwarmSdk.Hashing.Signer
{
    /// <summary>
    /// secp256k1 primitives over NBitcoin.Secp256k1, a managed port of libsecp256k1, reproducing Ethereum's EIP-191
    /// personal-message signing/recovery and EIP-55 address checksum. Signing is deterministic (RFC 6979), with a low s.
    /// </summary>
    internal static class Secp256k1
    {
        // Consts.
        public const int PrivateKeySize = 32;
        public const int PublicKeySize = 64;
        public const int SignatureSize = 65;
        private const int AddressSize = 20;
        private const int CompactSignatureSize = 64;
        private const byte RecoveryIdOffset = 27;
        private const byte Eip191Version = 0x19;
        private const int UncompressedPublicKeySize = 65;

        // Fields.
        private static readonly byte[] Eip191Prefix = BuildEip191Prefix();

        /// <summary>
        /// p - n, big-endian: the x of R is r + n for a recovery id of 2 or 3, and it must stay below the prime p of
        /// the field
        /// </summary>
        private static readonly byte[] PrimeMinusOrder =
            Convert.FromHexString("000000000000000000000000000000014551231950b75fc4402da1722fc9baee");

        // Methods.
        /// <summary>
        /// Derive the 64-byte uncompressed public key (without the 0x04 prefix) from a private key.
        /// </summary>
        public static byte[] GetPublicKey(ReadOnlySpan<byte> privateKey)
        {
            using var key = BuildPrivateKey(privateKey);
            return EncodePublicKey(key.CreatePubKey());
        }

        /// <summary>
        /// Derive the 20-byte address from a 64-byte uncompressed public key.
        /// </summary>
        public static byte[] PublicKeyToAddressBytes(ReadOnlySpan<byte> publicKey, Hasher? hasher = null)
        {
            if (publicKey.Length != PublicKeySize)
                throw new ArgumentOutOfRangeException(nameof(publicKey));

            return (hasher ?? new Hasher()).ComputeHash(publicKey)[12..];
        }

        /// <summary>
        /// Recover the 64-byte public key from a 65-byte r||s||v signature over an EIP-191
        /// prefixed digest. A signature with a high s recovers as the one with the low s.
        /// </summary>
        /// <exception cref="ArgumentException">The signature recovers no public key: its recovery id is not in
        /// 27..30, its r or s is not in [1, n - 1], or no point of the curve has the x it implies</exception>
        public static byte[] RecoverPublicKey(ReadOnlySpan<byte> digest, ReadOnlySpan<byte> signature, Hasher? hasher = null)
        {
            if (signature.Length != SignatureSize)
                throw new ArgumentOutOfRangeException(nameof(signature));

            var recoveryId = signature[64] - RecoveryIdOffset;
            if (recoveryId is < 0 or > 3)
                throw new ArgumentException("Invalid signature recovery id", nameof(signature));

            //NBitcoin.Secp256k1 doesn't check it, and recovers there a key that signed nothing
            if (recoveryId >= 2 && signature[..32].SequenceCompareTo(PrimeMinusOrder) >= 0)
                throw new ArgumentException("Cannot recover public key from signature", nameof(signature));

            var hash = HashEthereumMessage(digest, hasher);
            if (!SecpRecoverableECDSASignature.TryCreateFromCompact(
                    signature[..CompactSignatureSize], recoveryId, out var recoverableSignature) ||
                !ECPubKey.TryRecover(Context.Instance, recoverableSignature, hash, out var publicKey))
                throw new ArgumentException("Cannot recover public key from signature", nameof(signature));

            return EncodePublicKey(publicKey);
        }

        /// <summary>
        /// Sign an EIP-191 prefixed digest, returning a 65-byte r||s||v signature (v = recId + 27).
        /// </summary>
        public static byte[] Sign(ReadOnlySpan<byte> digest, ReadOnlySpan<byte> privateKey, Hasher? hasher = null)
        {
            using var key = BuildPrivateKey(privateKey);
            var hash = HashEthereumMessage(digest, hasher);

            //the nonce is the one of RFC 6979, and the signature comes with a low s and the recovery id of the one
            if (!key.TrySignRecoverable(hash, out var recoverableSignature) || recoverableSignature is null)
                throw new InvalidOperationException("Cannot sign the digest");

            var signature = new byte[SignatureSize];
            recoverableSignature.WriteToSpanCompact(signature.AsSpan(0, CompactSignatureSize), out var recoveryId);
            signature[64] = (byte)(recoveryId + RecoveryIdOffset);
            return signature;
        }

        /// <summary>
        /// Encode a 20-byte address as an EIP-55 mixed-case checksum string with "0x" prefix.
        /// </summary>
        public static string ToChecksumAddress(ReadOnlySpan<byte> address, Hasher? hasher = null)
        {
            if (address.Length != AddressSize)
                throw new ArgumentOutOfRangeException(nameof(address));

            var lower = address.ToHex();
            var hash = (hasher ?? new Hasher()).ComputeHash(Encoding.ASCII.GetBytes(lower));

            var chars = new char[2 + (AddressSize * 2)];
            chars[0] = '0';
            chars[1] = 'x';
            for (var i = 0; i < AddressSize * 2; i++)
            {
                var c = lower[i];
                var nibble = (i & 1) == 0 ? hash[i >> 1] >> 4 : hash[i >> 1] & 0xF;
                chars[2 + i] = nibble > 7 ? char.ToUpperInvariant(c) : c;
            }

            return new string(chars);
        }

        // Helpers.
        private static byte[] BuildEip191Prefix()
        {
            var tag = "Ethereum Signed Message:\n"u8.ToArray();
            var prefix = new byte[1 + tag.Length];
            prefix[0] = Eip191Version;
            tag.CopyTo(prefix, 1);
            return prefix;
        }

        /// <exception cref="ArgumentOutOfRangeException">The key is not 32 bytes, or not in [1, n - 1]</exception>
        private static ECPrivKey BuildPrivateKey(ReadOnlySpan<byte> privateKey)
        {
            if (privateKey.Length != PrivateKeySize)
                throw new ArgumentOutOfRangeException(nameof(privateKey));
            if (!Context.Instance.TryCreateECPrivKey(privateKey, out var key))
                throw new ArgumentOutOfRangeException(nameof(privateKey), "The private key is not in [1, n - 1]");
            return key;
        }

        private static byte[] EncodePublicKey(ECPubKey publicKey)
        {
            Span<byte> encoded = stackalloc byte[UncompressedPublicKeySize];
            publicKey.WriteToSpan(false, encoded, out _);
            return encoded[1..].ToArray();
        }

        private static byte[] HashEthereumMessage(ReadOnlySpan<byte> message, Hasher? hasher)
        {
            var lengthText = message.Length.ToString(CultureInfo.InvariantCulture);
            var prefixLength = Eip191Prefix.Length + lengthText.Length;

            var buffer = new byte[prefixLength + message.Length];
            Eip191Prefix.CopyTo(buffer.AsSpan());
            Encoding.ASCII.GetBytes(lengthText, buffer.AsSpan(Eip191Prefix.Length));
            message.CopyTo(buffer.AsSpan(prefixLength));

            return (hasher ?? new Hasher()).ComputeHash(buffer);
        }
    }
}

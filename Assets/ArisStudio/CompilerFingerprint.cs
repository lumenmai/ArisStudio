// Copyright 2026 lumenmai
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ArisStudio
{
    // BinaryWriter encodes integers and binary32 in little-endian order.
    internal static class CompilerFingerprint
    {
        internal const string StagedTransitionVersion = "aris.staged-transitions/v2";

        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        internal static void WriteString(BinaryWriter writer, string value)
        {
            var bytes = Utf8.GetBytes(value ?? string.Empty);
            writer.Write(bytes.Length);
            writer.Write(bytes);
        }

        internal static void WriteFloat(BinaryWriter writer, float value) => writer.Write(value == 0f ? 0f : value);

        internal static byte[] Hash(Action<BinaryWriter> serialize)
        {
            using (var buffer = new MemoryStream())
            using (var writer = new BinaryWriter(buffer, Utf8, true))
            using (var sha = SHA256.Create())
            {
                serialize(writer);
                writer.Flush();
                buffer.Position = 0;
                return sha.ComputeHash(buffer);
            }
        }

        internal static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
    }
}

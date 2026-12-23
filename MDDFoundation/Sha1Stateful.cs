using System;
using System.IO;

namespace MDDFoundation
{
    /// <summary>
    /// SHA-1 whose intermediate state can be exported and later re-imported, so a resumed copy can
    /// continue hashing without rereading the part of the file it already has. Slower than the
    /// platform SHA-1 (no SHA instructions), but the compression function is fully unrolled with the
    /// message schedule held in locals, which runs several times faster than the original
    /// array-and-branch version. <see cref="ExportState"/> / <see cref="ImportState"/> keep the
    /// original version-1 blob layout, so states saved by earlier builds still resume.
    /// </summary>
    public sealed class Sha1Stateful
    {
        private readonly byte[] _block = new byte[64];
        private int _blockLen;
        private ulong _totalBytes;

        private uint _h0, _h1, _h2, _h3, _h4;

        public Sha1Stateful() { Reset(); }

        public void Reset()
        {
            _h0 = 0x67452301u;
            _h1 = 0xEFCDAB89u;
            _h2 = 0x98BADCFEu;
            _h3 = 0x10325476u;
            _h4 = 0xC3D2E1F0u;

            _blockLen = 0;
            _totalBytes = 0;
        }

        public void Update(byte[] buffer, int offset, int count)
        {
            if (buffer == null) throw new ArgumentNullException("buffer");
            if (offset < 0 || count < 0 || offset + count > buffer.Length) throw new ArgumentOutOfRangeException();

            _totalBytes += (ulong)count;

            int idx = offset;
            int remaining = count;

            if (_blockLen > 0)
            {
                int toCopy = Math.Min(64 - _blockLen, remaining);
                Buffer.BlockCopy(buffer, idx, _block, _blockLen, toCopy);
                _blockLen += toCopy;
                idx += toCopy;
                remaining -= toCopy;

                if (_blockLen == 64)
                {
                    ProcessBlocks(_block, 0, 1);
                    _blockLen = 0;
                }
            }

            int blocks = remaining / 64;
            if (blocks > 0)
            {
                ProcessBlocks(buffer, idx, blocks);
                idx += blocks * 64;
                remaining -= blocks * 64;
            }

            if (remaining > 0)
            {
                Buffer.BlockCopy(buffer, idx, _block, 0, remaining);
                _blockLen = remaining;
            }
        }

        public byte[] FinalizeHash()
        {
            ulong totalBits = _totalBytes * 8UL;

            _block[_blockLen++] = 0x80;

            if (_blockLen > 56)
            {
                for (int i = _blockLen; i < 64; i++) _block[i] = 0;
                ProcessBlocks(_block, 0, 1);
                _blockLen = 0;
            }

            for (int i = _blockLen; i < 56; i++) _block[i] = 0;

            WriteUInt64BE(_block, 56, totalBits);
            ProcessBlocks(_block, 0, 1);
            _blockLen = 0;

            byte[] digest = new byte[20];
            WriteUInt32BE(digest, 0, _h0);
            WriteUInt32BE(digest, 4, _h1);
            WriteUInt32BE(digest, 8, _h2);
            WriteUInt32BE(digest, 12, _h3);
            WriteUInt32BE(digest, 16, _h4);
            return digest;
        }

        public byte[] ExportState()
        {
            const int magic = unchecked((int)0x53484131); // "SHA1"
            const int ver = 1;

            byte[] blob = new byte[
                4 + 4 +
                4 * 5 +
                8 +
                4 +
                64];

            int p = 0;
            WriteInt32LE(blob, ref p, magic);
            WriteInt32LE(blob, ref p, ver);

            WriteUInt32LE(blob, ref p, _h0);
            WriteUInt32LE(blob, ref p, _h1);
            WriteUInt32LE(blob, ref p, _h2);
            WriteUInt32LE(blob, ref p, _h3);
            WriteUInt32LE(blob, ref p, _h4);

            WriteUInt64LE(blob, ref p, _totalBytes);
            WriteInt32LE(blob, ref p, _blockLen);

            Buffer.BlockCopy(_block, 0, blob, p, 64);

            return blob;
        }

        public void ImportState(byte[] blob)
        {
            if (blob == null) throw new ArgumentNullException("blob");
            if (blob.Length != (4 + 4 + 4 * 5 + 8 + 4 + 64))
                throw new IOException("Invalid SHA1 state blob length: " + blob.Length);

            int p = 0;
            int magic = ReadInt32LE(blob, ref p);
            int ver = ReadInt32LE(blob, ref p);

            if (magic != unchecked((int)0x53484131) || ver != 1)
                throw new IOException("Invalid SHA1 state blob header/version.");

            _h0 = ReadUInt32LE(blob, ref p);
            _h1 = ReadUInt32LE(blob, ref p);
            _h2 = ReadUInt32LE(blob, ref p);
            _h3 = ReadUInt32LE(blob, ref p);
            _h4 = ReadUInt32LE(blob, ref p);

            _totalBytes = ReadUInt64LE(blob, ref p);
            _blockLen = ReadInt32LE(blob, ref p);

            if (_blockLen < 0 || _blockLen > 64)
                throw new IOException("Invalid SHA1 state blob (blockLen out of range).");

            Buffer.BlockCopy(blob, p, _block, 0, 64);
        }

        // 80 unrolled rounds (machine-generated): the working variables are renamed each round instead
        // of shuffled, and the 16-word message schedule is kept in locals rather than an array.
        // Verified against the platform SHA-1 and against state blobs from the previous implementation.
        private unsafe void ProcessBlocks(byte[] buffer, int offset, int blocks)
        {
            uint h0 = _h0, h1 = _h1, h2 = _h2, h3 = _h3, h4 = _h4;
            fixed (byte* start = &buffer[offset])
            {
                byte* p = start;
                for (int n = 0; n < blocks; n++, p += 64)
                {
                    uint w0 = BE(p), w1 = BE(p + 4), w2 = BE(p + 8), w3 = BE(p + 12),
                         w4 = BE(p + 16), w5 = BE(p + 20), w6 = BE(p + 24), w7 = BE(p + 28),
                         w8 = BE(p + 32), w9 = BE(p + 36), w10 = BE(p + 40), w11 = BE(p + 44),
                         w12 = BE(p + 48), w13 = BE(p + 52), w14 = BE(p + 56), w15 = BE(p + 60);
                    uint a = h0, b = h1, c = h2, d = h3, e = h4, x;

                    e += ((a << 5) | (a >> 27)) + (d ^ (b & (c ^ d))) + 0x5A827999u + w0; b = (b << 30) | (b >> 2);
                    d += ((e << 5) | (e >> 27)) + (c ^ (a & (b ^ c))) + 0x5A827999u + w1; a = (a << 30) | (a >> 2);
                    c += ((d << 5) | (d >> 27)) + (b ^ (e & (a ^ b))) + 0x5A827999u + w2; e = (e << 30) | (e >> 2);
                    b += ((c << 5) | (c >> 27)) + (a ^ (d & (e ^ a))) + 0x5A827999u + w3; d = (d << 30) | (d >> 2);
                    a += ((b << 5) | (b >> 27)) + (e ^ (c & (d ^ e))) + 0x5A827999u + w4; c = (c << 30) | (c >> 2);
                    e += ((a << 5) | (a >> 27)) + (d ^ (b & (c ^ d))) + 0x5A827999u + w5; b = (b << 30) | (b >> 2);
                    d += ((e << 5) | (e >> 27)) + (c ^ (a & (b ^ c))) + 0x5A827999u + w6; a = (a << 30) | (a >> 2);
                    c += ((d << 5) | (d >> 27)) + (b ^ (e & (a ^ b))) + 0x5A827999u + w7; e = (e << 30) | (e >> 2);
                    b += ((c << 5) | (c >> 27)) + (a ^ (d & (e ^ a))) + 0x5A827999u + w8; d = (d << 30) | (d >> 2);
                    a += ((b << 5) | (b >> 27)) + (e ^ (c & (d ^ e))) + 0x5A827999u + w9; c = (c << 30) | (c >> 2);
                    e += ((a << 5) | (a >> 27)) + (d ^ (b & (c ^ d))) + 0x5A827999u + w10; b = (b << 30) | (b >> 2);
                    d += ((e << 5) | (e >> 27)) + (c ^ (a & (b ^ c))) + 0x5A827999u + w11; a = (a << 30) | (a >> 2);
                    c += ((d << 5) | (d >> 27)) + (b ^ (e & (a ^ b))) + 0x5A827999u + w12; e = (e << 30) | (e >> 2);
                    b += ((c << 5) | (c >> 27)) + (a ^ (d & (e ^ a))) + 0x5A827999u + w13; d = (d << 30) | (d >> 2);
                    a += ((b << 5) | (b >> 27)) + (e ^ (c & (d ^ e))) + 0x5A827999u + w14; c = (c << 30) | (c >> 2);
                    e += ((a << 5) | (a >> 27)) + (d ^ (b & (c ^ d))) + 0x5A827999u + w15; b = (b << 30) | (b >> 2);
                    x = w13 ^ w8 ^ w2 ^ w0; w0 = (x << 1) | (x >> 31);
                    d += ((e << 5) | (e >> 27)) + (c ^ (a & (b ^ c))) + 0x5A827999u + w0; a = (a << 30) | (a >> 2);
                    x = w14 ^ w9 ^ w3 ^ w1; w1 = (x << 1) | (x >> 31);
                    c += ((d << 5) | (d >> 27)) + (b ^ (e & (a ^ b))) + 0x5A827999u + w1; e = (e << 30) | (e >> 2);
                    x = w15 ^ w10 ^ w4 ^ w2; w2 = (x << 1) | (x >> 31);
                    b += ((c << 5) | (c >> 27)) + (a ^ (d & (e ^ a))) + 0x5A827999u + w2; d = (d << 30) | (d >> 2);
                    x = w0 ^ w11 ^ w5 ^ w3; w3 = (x << 1) | (x >> 31);
                    a += ((b << 5) | (b >> 27)) + (e ^ (c & (d ^ e))) + 0x5A827999u + w3; c = (c << 30) | (c >> 2);
                    x = w1 ^ w12 ^ w6 ^ w4; w4 = (x << 1) | (x >> 31);
                    e += ((a << 5) | (a >> 27)) + (b ^ c ^ d) + 0x6ED9EBA1u + w4; b = (b << 30) | (b >> 2);
                    x = w2 ^ w13 ^ w7 ^ w5; w5 = (x << 1) | (x >> 31);
                    d += ((e << 5) | (e >> 27)) + (a ^ b ^ c) + 0x6ED9EBA1u + w5; a = (a << 30) | (a >> 2);
                    x = w3 ^ w14 ^ w8 ^ w6; w6 = (x << 1) | (x >> 31);
                    c += ((d << 5) | (d >> 27)) + (e ^ a ^ b) + 0x6ED9EBA1u + w6; e = (e << 30) | (e >> 2);
                    x = w4 ^ w15 ^ w9 ^ w7; w7 = (x << 1) | (x >> 31);
                    b += ((c << 5) | (c >> 27)) + (d ^ e ^ a) + 0x6ED9EBA1u + w7; d = (d << 30) | (d >> 2);
                    x = w5 ^ w0 ^ w10 ^ w8; w8 = (x << 1) | (x >> 31);
                    a += ((b << 5) | (b >> 27)) + (c ^ d ^ e) + 0x6ED9EBA1u + w8; c = (c << 30) | (c >> 2);
                    x = w6 ^ w1 ^ w11 ^ w9; w9 = (x << 1) | (x >> 31);
                    e += ((a << 5) | (a >> 27)) + (b ^ c ^ d) + 0x6ED9EBA1u + w9; b = (b << 30) | (b >> 2);
                    x = w7 ^ w2 ^ w12 ^ w10; w10 = (x << 1) | (x >> 31);
                    d += ((e << 5) | (e >> 27)) + (a ^ b ^ c) + 0x6ED9EBA1u + w10; a = (a << 30) | (a >> 2);
                    x = w8 ^ w3 ^ w13 ^ w11; w11 = (x << 1) | (x >> 31);
                    c += ((d << 5) | (d >> 27)) + (e ^ a ^ b) + 0x6ED9EBA1u + w11; e = (e << 30) | (e >> 2);
                    x = w9 ^ w4 ^ w14 ^ w12; w12 = (x << 1) | (x >> 31);
                    b += ((c << 5) | (c >> 27)) + (d ^ e ^ a) + 0x6ED9EBA1u + w12; d = (d << 30) | (d >> 2);
                    x = w10 ^ w5 ^ w15 ^ w13; w13 = (x << 1) | (x >> 31);
                    a += ((b << 5) | (b >> 27)) + (c ^ d ^ e) + 0x6ED9EBA1u + w13; c = (c << 30) | (c >> 2);
                    x = w11 ^ w6 ^ w0 ^ w14; w14 = (x << 1) | (x >> 31);
                    e += ((a << 5) | (a >> 27)) + (b ^ c ^ d) + 0x6ED9EBA1u + w14; b = (b << 30) | (b >> 2);
                    x = w12 ^ w7 ^ w1 ^ w15; w15 = (x << 1) | (x >> 31);
                    d += ((e << 5) | (e >> 27)) + (a ^ b ^ c) + 0x6ED9EBA1u + w15; a = (a << 30) | (a >> 2);
                    x = w13 ^ w8 ^ w2 ^ w0; w0 = (x << 1) | (x >> 31);
                    c += ((d << 5) | (d >> 27)) + (e ^ a ^ b) + 0x6ED9EBA1u + w0; e = (e << 30) | (e >> 2);
                    x = w14 ^ w9 ^ w3 ^ w1; w1 = (x << 1) | (x >> 31);
                    b += ((c << 5) | (c >> 27)) + (d ^ e ^ a) + 0x6ED9EBA1u + w1; d = (d << 30) | (d >> 2);
                    x = w15 ^ w10 ^ w4 ^ w2; w2 = (x << 1) | (x >> 31);
                    a += ((b << 5) | (b >> 27)) + (c ^ d ^ e) + 0x6ED9EBA1u + w2; c = (c << 30) | (c >> 2);
                    x = w0 ^ w11 ^ w5 ^ w3; w3 = (x << 1) | (x >> 31);
                    e += ((a << 5) | (a >> 27)) + (b ^ c ^ d) + 0x6ED9EBA1u + w3; b = (b << 30) | (b >> 2);
                    x = w1 ^ w12 ^ w6 ^ w4; w4 = (x << 1) | (x >> 31);
                    d += ((e << 5) | (e >> 27)) + (a ^ b ^ c) + 0x6ED9EBA1u + w4; a = (a << 30) | (a >> 2);
                    x = w2 ^ w13 ^ w7 ^ w5; w5 = (x << 1) | (x >> 31);
                    c += ((d << 5) | (d >> 27)) + (e ^ a ^ b) + 0x6ED9EBA1u + w5; e = (e << 30) | (e >> 2);
                    x = w3 ^ w14 ^ w8 ^ w6; w6 = (x << 1) | (x >> 31);
                    b += ((c << 5) | (c >> 27)) + (d ^ e ^ a) + 0x6ED9EBA1u + w6; d = (d << 30) | (d >> 2);
                    x = w4 ^ w15 ^ w9 ^ w7; w7 = (x << 1) | (x >> 31);
                    a += ((b << 5) | (b >> 27)) + (c ^ d ^ e) + 0x6ED9EBA1u + w7; c = (c << 30) | (c >> 2);
                    x = w5 ^ w0 ^ w10 ^ w8; w8 = (x << 1) | (x >> 31);
                    e += ((a << 5) | (a >> 27)) + ((b & c) | (d & (b | c))) + 0x8F1BBCDCu + w8; b = (b << 30) | (b >> 2);
                    x = w6 ^ w1 ^ w11 ^ w9; w9 = (x << 1) | (x >> 31);
                    d += ((e << 5) | (e >> 27)) + ((a & b) | (c & (a | b))) + 0x8F1BBCDCu + w9; a = (a << 30) | (a >> 2);
                    x = w7 ^ w2 ^ w12 ^ w10; w10 = (x << 1) | (x >> 31);
                    c += ((d << 5) | (d >> 27)) + ((e & a) | (b & (e | a))) + 0x8F1BBCDCu + w10; e = (e << 30) | (e >> 2);
                    x = w8 ^ w3 ^ w13 ^ w11; w11 = (x << 1) | (x >> 31);
                    b += ((c << 5) | (c >> 27)) + ((d & e) | (a & (d | e))) + 0x8F1BBCDCu + w11; d = (d << 30) | (d >> 2);
                    x = w9 ^ w4 ^ w14 ^ w12; w12 = (x << 1) | (x >> 31);
                    a += ((b << 5) | (b >> 27)) + ((c & d) | (e & (c | d))) + 0x8F1BBCDCu + w12; c = (c << 30) | (c >> 2);
                    x = w10 ^ w5 ^ w15 ^ w13; w13 = (x << 1) | (x >> 31);
                    e += ((a << 5) | (a >> 27)) + ((b & c) | (d & (b | c))) + 0x8F1BBCDCu + w13; b = (b << 30) | (b >> 2);
                    x = w11 ^ w6 ^ w0 ^ w14; w14 = (x << 1) | (x >> 31);
                    d += ((e << 5) | (e >> 27)) + ((a & b) | (c & (a | b))) + 0x8F1BBCDCu + w14; a = (a << 30) | (a >> 2);
                    x = w12 ^ w7 ^ w1 ^ w15; w15 = (x << 1) | (x >> 31);
                    c += ((d << 5) | (d >> 27)) + ((e & a) | (b & (e | a))) + 0x8F1BBCDCu + w15; e = (e << 30) | (e >> 2);
                    x = w13 ^ w8 ^ w2 ^ w0; w0 = (x << 1) | (x >> 31);
                    b += ((c << 5) | (c >> 27)) + ((d & e) | (a & (d | e))) + 0x8F1BBCDCu + w0; d = (d << 30) | (d >> 2);
                    x = w14 ^ w9 ^ w3 ^ w1; w1 = (x << 1) | (x >> 31);
                    a += ((b << 5) | (b >> 27)) + ((c & d) | (e & (c | d))) + 0x8F1BBCDCu + w1; c = (c << 30) | (c >> 2);
                    x = w15 ^ w10 ^ w4 ^ w2; w2 = (x << 1) | (x >> 31);
                    e += ((a << 5) | (a >> 27)) + ((b & c) | (d & (b | c))) + 0x8F1BBCDCu + w2; b = (b << 30) | (b >> 2);
                    x = w0 ^ w11 ^ w5 ^ w3; w3 = (x << 1) | (x >> 31);
                    d += ((e << 5) | (e >> 27)) + ((a & b) | (c & (a | b))) + 0x8F1BBCDCu + w3; a = (a << 30) | (a >> 2);
                    x = w1 ^ w12 ^ w6 ^ w4; w4 = (x << 1) | (x >> 31);
                    c += ((d << 5) | (d >> 27)) + ((e & a) | (b & (e | a))) + 0x8F1BBCDCu + w4; e = (e << 30) | (e >> 2);
                    x = w2 ^ w13 ^ w7 ^ w5; w5 = (x << 1) | (x >> 31);
                    b += ((c << 5) | (c >> 27)) + ((d & e) | (a & (d | e))) + 0x8F1BBCDCu + w5; d = (d << 30) | (d >> 2);
                    x = w3 ^ w14 ^ w8 ^ w6; w6 = (x << 1) | (x >> 31);
                    a += ((b << 5) | (b >> 27)) + ((c & d) | (e & (c | d))) + 0x8F1BBCDCu + w6; c = (c << 30) | (c >> 2);
                    x = w4 ^ w15 ^ w9 ^ w7; w7 = (x << 1) | (x >> 31);
                    e += ((a << 5) | (a >> 27)) + ((b & c) | (d & (b | c))) + 0x8F1BBCDCu + w7; b = (b << 30) | (b >> 2);
                    x = w5 ^ w0 ^ w10 ^ w8; w8 = (x << 1) | (x >> 31);
                    d += ((e << 5) | (e >> 27)) + ((a & b) | (c & (a | b))) + 0x8F1BBCDCu + w8; a = (a << 30) | (a >> 2);
                    x = w6 ^ w1 ^ w11 ^ w9; w9 = (x << 1) | (x >> 31);
                    c += ((d << 5) | (d >> 27)) + ((e & a) | (b & (e | a))) + 0x8F1BBCDCu + w9; e = (e << 30) | (e >> 2);
                    x = w7 ^ w2 ^ w12 ^ w10; w10 = (x << 1) | (x >> 31);
                    b += ((c << 5) | (c >> 27)) + ((d & e) | (a & (d | e))) + 0x8F1BBCDCu + w10; d = (d << 30) | (d >> 2);
                    x = w8 ^ w3 ^ w13 ^ w11; w11 = (x << 1) | (x >> 31);
                    a += ((b << 5) | (b >> 27)) + ((c & d) | (e & (c | d))) + 0x8F1BBCDCu + w11; c = (c << 30) | (c >> 2);
                    x = w9 ^ w4 ^ w14 ^ w12; w12 = (x << 1) | (x >> 31);
                    e += ((a << 5) | (a >> 27)) + (b ^ c ^ d) + 0xCA62C1D6u + w12; b = (b << 30) | (b >> 2);
                    x = w10 ^ w5 ^ w15 ^ w13; w13 = (x << 1) | (x >> 31);
                    d += ((e << 5) | (e >> 27)) + (a ^ b ^ c) + 0xCA62C1D6u + w13; a = (a << 30) | (a >> 2);
                    x = w11 ^ w6 ^ w0 ^ w14; w14 = (x << 1) | (x >> 31);
                    c += ((d << 5) | (d >> 27)) + (e ^ a ^ b) + 0xCA62C1D6u + w14; e = (e << 30) | (e >> 2);
                    x = w12 ^ w7 ^ w1 ^ w15; w15 = (x << 1) | (x >> 31);
                    b += ((c << 5) | (c >> 27)) + (d ^ e ^ a) + 0xCA62C1D6u + w15; d = (d << 30) | (d >> 2);
                    x = w13 ^ w8 ^ w2 ^ w0; w0 = (x << 1) | (x >> 31);
                    a += ((b << 5) | (b >> 27)) + (c ^ d ^ e) + 0xCA62C1D6u + w0; c = (c << 30) | (c >> 2);
                    x = w14 ^ w9 ^ w3 ^ w1; w1 = (x << 1) | (x >> 31);
                    e += ((a << 5) | (a >> 27)) + (b ^ c ^ d) + 0xCA62C1D6u + w1; b = (b << 30) | (b >> 2);
                    x = w15 ^ w10 ^ w4 ^ w2; w2 = (x << 1) | (x >> 31);
                    d += ((e << 5) | (e >> 27)) + (a ^ b ^ c) + 0xCA62C1D6u + w2; a = (a << 30) | (a >> 2);
                    x = w0 ^ w11 ^ w5 ^ w3; w3 = (x << 1) | (x >> 31);
                    c += ((d << 5) | (d >> 27)) + (e ^ a ^ b) + 0xCA62C1D6u + w3; e = (e << 30) | (e >> 2);
                    x = w1 ^ w12 ^ w6 ^ w4; w4 = (x << 1) | (x >> 31);
                    b += ((c << 5) | (c >> 27)) + (d ^ e ^ a) + 0xCA62C1D6u + w4; d = (d << 30) | (d >> 2);
                    x = w2 ^ w13 ^ w7 ^ w5; w5 = (x << 1) | (x >> 31);
                    a += ((b << 5) | (b >> 27)) + (c ^ d ^ e) + 0xCA62C1D6u + w5; c = (c << 30) | (c >> 2);
                    x = w3 ^ w14 ^ w8 ^ w6; w6 = (x << 1) | (x >> 31);
                    e += ((a << 5) | (a >> 27)) + (b ^ c ^ d) + 0xCA62C1D6u + w6; b = (b << 30) | (b >> 2);
                    x = w4 ^ w15 ^ w9 ^ w7; w7 = (x << 1) | (x >> 31);
                    d += ((e << 5) | (e >> 27)) + (a ^ b ^ c) + 0xCA62C1D6u + w7; a = (a << 30) | (a >> 2);
                    x = w5 ^ w0 ^ w10 ^ w8; w8 = (x << 1) | (x >> 31);
                    c += ((d << 5) | (d >> 27)) + (e ^ a ^ b) + 0xCA62C1D6u + w8; e = (e << 30) | (e >> 2);
                    x = w6 ^ w1 ^ w11 ^ w9; w9 = (x << 1) | (x >> 31);
                    b += ((c << 5) | (c >> 27)) + (d ^ e ^ a) + 0xCA62C1D6u + w9; d = (d << 30) | (d >> 2);
                    x = w7 ^ w2 ^ w12 ^ w10; w10 = (x << 1) | (x >> 31);
                    a += ((b << 5) | (b >> 27)) + (c ^ d ^ e) + 0xCA62C1D6u + w10; c = (c << 30) | (c >> 2);
                    x = w8 ^ w3 ^ w13 ^ w11; w11 = (x << 1) | (x >> 31);
                    e += ((a << 5) | (a >> 27)) + (b ^ c ^ d) + 0xCA62C1D6u + w11; b = (b << 30) | (b >> 2);
                    x = w9 ^ w4 ^ w14 ^ w12; w12 = (x << 1) | (x >> 31);
                    d += ((e << 5) | (e >> 27)) + (a ^ b ^ c) + 0xCA62C1D6u + w12; a = (a << 30) | (a >> 2);
                    x = w10 ^ w5 ^ w15 ^ w13; w13 = (x << 1) | (x >> 31);
                    c += ((d << 5) | (d >> 27)) + (e ^ a ^ b) + 0xCA62C1D6u + w13; e = (e << 30) | (e >> 2);
                    x = w11 ^ w6 ^ w0 ^ w14; w14 = (x << 1) | (x >> 31);
                    b += ((c << 5) | (c >> 27)) + (d ^ e ^ a) + 0xCA62C1D6u + w14; d = (d << 30) | (d >> 2);
                    x = w12 ^ w7 ^ w1 ^ w15; w15 = (x << 1) | (x >> 31);
                    a += ((b << 5) | (b >> 27)) + (c ^ d ^ e) + 0xCA62C1D6u + w15; c = (c << 30) | (c >> 2);
                    h0 += a; h1 += b; h2 += c; h3 += d; h4 += e;
                }
            }
            _h0 = h0; _h1 = h1; _h2 = h2; _h3 = h3; _h4 = h4;
        }

        private static unsafe uint BE(byte* p)
        {
            return ((uint)p[0] << 24) | ((uint)p[1] << 16) | ((uint)p[2] << 8) | p[3];
        }

        private static void WriteUInt32BE(byte[] b, int o, uint v)
        {
            b[o] = (byte)(v >> 24);
            b[o + 1] = (byte)(v >> 16);
            b[o + 2] = (byte)(v >> 8);
            b[o + 3] = (byte)v;
        }

        private static void WriteUInt64BE(byte[] b, int o, ulong v)
        {
            b[o] = (byte)(v >> 56);
            b[o + 1] = (byte)(v >> 48);
            b[o + 2] = (byte)(v >> 40);
            b[o + 3] = (byte)(v >> 32);
            b[o + 4] = (byte)(v >> 24);
            b[o + 5] = (byte)(v >> 16);
            b[o + 6] = (byte)(v >> 8);
            b[o + 7] = (byte)v;
        }

        private static void WriteInt32LE(byte[] b, ref int p, int v)
        {
            b[p++] = (byte)v;
            b[p++] = (byte)(v >> 8);
            b[p++] = (byte)(v >> 16);
            b[p++] = (byte)(v >> 24);
        }

        private static void WriteUInt32LE(byte[] b, ref int p, uint v)
        {
            b[p++] = (byte)v;
            b[p++] = (byte)(v >> 8);
            b[p++] = (byte)(v >> 16);
            b[p++] = (byte)(v >> 24);
        }

        private static void WriteUInt64LE(byte[] b, ref int p, ulong v)
        {
            b[p++] = (byte)v;
            b[p++] = (byte)(v >> 8);
            b[p++] = (byte)(v >> 16);
            b[p++] = (byte)(v >> 24);
            b[p++] = (byte)(v >> 32);
            b[p++] = (byte)(v >> 40);
            b[p++] = (byte)(v >> 48);
            b[p++] = (byte)(v >> 56);
        }

        private static int ReadInt32LE(byte[] b, ref int p)
        {
            int v = b[p] | (b[p + 1] << 8) | (b[p + 2] << 16) | (b[p + 3] << 24);
            p += 4;
            return v;
        }

        private static uint ReadUInt32LE(byte[] b, ref int p)
        {
            uint v = (uint)(b[p] | (b[p + 1] << 8) | (b[p + 2] << 16) | (b[p + 3] << 24));
            p += 4;
            return v;
        }

        private static ulong ReadUInt64LE(byte[] b, ref int p)
        {
            ulong v =
                (ulong)b[p] |
                ((ulong)b[p + 1] << 8) |
                ((ulong)b[p + 2] << 16) |
                ((ulong)b[p + 3] << 24) |
                ((ulong)b[p + 4] << 32) |
                ((ulong)b[p + 5] << 40) |
                ((ulong)b[p + 6] << 48) |
                ((ulong)b[p + 7] << 56);
            p += 8;
            return v;
        }
    }
}

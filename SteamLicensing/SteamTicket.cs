using System;
using System.Security.Cryptography;

namespace SteamLicensing
{
    // Reads a Steam ticket and checks that Valve really signed it.
    public sealed class SteamTicket
    {
        // Valve's public key. Safe to share, it can only check tickets, not make them.
        const string ValveKey =
            "3+wa1iwQZiwXNToUsHxZEX+d09greuPgFc0ZHkboe4d0ohhGMakDFHmCjulFokkS" +
            "qSNoc4nPaaGxYUa9wb6/1gEb2IHU3JD7/k9Sc2bLlXDXxY66HHozdaFiNEa7YLeA" +
            "aPoTp3qKN0uexvRdXzqZ+Z7EOuljoruIGSjg5xTAQok=";
        const byte ValveExponent = 17;

        const int SignatureSize = 128;
        const int SmallestBody = 42;

        public ulong SteamId { get; private set; }
        public uint AppId { get; private set; }
        public DateTime Expires { get; private set; }

        // Returns null if the ticket is broken or not signed by Valve.
        public static SteamTicket Read(byte[] data, int size)
        {
            if (data == null || size < 4 || size > data.Length)
                return null;

            // Skip the session part. It is not signed, so we do not trust it.
            int start = 0;
            if (BitConverter.ToUInt32(data, 0) == 20)
                start = 56;

            if (size - start < SmallestBody + SignatureSize)
                return null;

            uint length = BitConverter.ToUInt32(data, start);
            if (length < SmallestBody || length > size - start - SignatureSize)
                return null;

            int bodySize = (int)length;
            if (!IsSignedByValve(data, start, bodySize))
                return null;

            return new SteamTicket
            {
                SteamId = BitConverter.ToUInt64(data, start + 8),
                AppId = BitConverter.ToUInt32(data, start + 16),
                Expires = DateTimeOffset.FromUnixTimeSeconds(BitConverter.ToUInt32(data, start + 36)).UtcDateTime
            };
        }

        static bool IsSignedByValve(byte[] data, int start, int bodySize)
        {
            var body = new byte[bodySize];
            var signature = new byte[SignatureSize];
            Buffer.BlockCopy(data, start, body, 0, bodySize);
            Buffer.BlockCopy(data, start + bodySize, signature, 0, SignatureSize);

            // Valve signs these tickets with SHA1, so we have to use it too.
            using (var rsa = new RSACryptoServiceProvider())
            using (var sha = new SHA1Managed())
            {
                rsa.ImportParameters(new RSAParameters
                {
                    Modulus = Convert.FromBase64String(ValveKey),
                    Exponent = new[] { ValveExponent }
                });

                return rsa.VerifyHash(sha.ComputeHash(body), signature, HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1);
            }
        }
    }
}

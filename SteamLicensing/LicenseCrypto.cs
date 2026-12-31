using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace SteamLicensing
{
    public static class LicenseCrypto
    {
        // Checks a signature made with your own private key.
        public static bool IsSigned(string publicKey, string text, string signature)
        {
            if (string.IsNullOrEmpty(publicKey) || string.IsNullOrEmpty(signature))
                return false;

            try
            {
                using (var rsa = new RSACryptoServiceProvider())
                using (var sha = new SHA256Managed())
                {
                    rsa.ImportParameters(new RSAParameters
                    {
                        Modulus = Convert.FromBase64String(publicKey),
                        Exponent = new byte[] { 1, 0, 1 }
                    });

                    byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
                    return rsa.VerifyHash(hash, Convert.FromBase64String(signature), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                }
            }
            catch (FormatException)
            {
                return false;
            }
            catch (CryptographicException)
            {
                return false;
            }
        }

        public static string HashFile(string path)
        {
            using (var sha = new SHA256Managed())
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                return ToHex(sha.ComputeHash(file), 32);
        }

        public static string HashText(string text)
        {
            using (var sha = new SHA256Managed())
                return ToHex(sha.ComputeHash(Encoding.UTF8.GetBytes(text)), 32);
        }

        public static string RandomCode()
        {
            var data = new byte[16];
            using (var random = new RNGCryptoServiceProvider())
                random.GetBytes(data);
            return ToHex(data, data.Length);
        }

        public static string ToHex(byte[] data, int size)
        {
            var text = new StringBuilder(size * 2);
            for (int i = 0; i < size; i++)
                text.Append(data[i].ToString("x2"));
            return text.ToString();
        }
    }
}

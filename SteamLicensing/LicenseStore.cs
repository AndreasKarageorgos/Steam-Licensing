#if UNITY_STANDALONE
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace SteamLicensing
{
    // Saves the pass encrypted with AES 256, so it only opens on this PC.
    public static class LicenseStore
    {
        // File layout: mark, random key, start block, encrypted pass, seal
        const int KeySize = 32;
        const int BlockSize = 16;
        const int SealSize = 32;
        const int MaxSize = 16 * 1024;
        static readonly byte[] Mark = { (byte)'S', (byte)'L', (byte)'P', 1 };

        static string hardware;

        static string SavePath
        {
            get { return Path.Combine(Application.persistentDataPath, "license.pass"); }
        }

        // Only parts that rarely change, so a new driver or screen does not lock anyone out.
        static string Hardware
        {
            get
            {
                if (hardware == null)
                {
                    hardware = LicenseSettings.GameAppId + "|" + SystemInfo.deviceUniqueIdentifier + "|" +
                        SystemInfo.deviceModel + "|" + SystemInfo.processorType;
                }
                return hardware;
            }
        }

        // A code for this PC. It is scrambled, so the server never sees the real parts.
        public static string Device
        {
            get { return LicenseCrypto.HashText(Hardware); }
        }

        public static void Save(string pass, string signature)
        {
            File.WriteAllBytes(SavePath, Lock(pass + "\n" + signature, Hardware));
        }

        // Returns false if there is no pass, or it is damaged or from another PC.
        public static bool Load(out string pass, out string signature)
        {
            pass = null;
            signature = null;

            var file = new FileInfo(SavePath);
            if (!file.Exists || file.Length > MaxSize)
                return false;

            string text = Unlock(File.ReadAllBytes(SavePath), Hardware);
            string[] lines = text == null ? new string[0] : text.Split('\n');
            if (lines.Length != 2)
                return false;

            pass = lines[0];
            signature = lines[1];
            return true;
        }

        public static void Delete()
        {
            File.Delete(SavePath);
        }

        static byte[] Lock(string text, string hardwareText)
        {
            // A new random key every time. Alone it opens nothing, it also needs this PC.
            var randomKey = new byte[KeySize];
            var startBlock = new byte[BlockSize];
            using (var random = new RNGCryptoServiceProvider())
            {
                random.GetBytes(randomKey);
                random.GetBytes(startBlock);
            }

            byte[] secret;
            using (AesManaged aes = MakeAes(randomKey, startBlock, hardwareText))
            using (ICryptoTransform encryptor = aes.CreateEncryptor())
            {
                byte[] plain = Encoding.UTF8.GetBytes(text);
                secret = encryptor.TransformFinalBlock(plain, 0, plain.Length);
            }

            var data = new byte[Mark.Length + KeySize + BlockSize + secret.Length + SealSize];
            int sealStart = data.Length - SealSize;
            Buffer.BlockCopy(Mark, 0, data, 0, Mark.Length);
            Buffer.BlockCopy(randomKey, 0, data, Mark.Length, KeySize);
            Buffer.BlockCopy(startBlock, 0, data, Mark.Length + KeySize, BlockSize);
            Buffer.BlockCopy(secret, 0, data, Mark.Length + KeySize + BlockSize, secret.Length);
            Buffer.BlockCopy(MakeSeal(data, sealStart, randomKey, hardwareText), 0, data, sealStart, SealSize);
            return data;
        }

        static string Unlock(byte[] data, string hardwareText)
        {
            int secretStart = Mark.Length + KeySize + BlockSize;
            int sealStart = data.Length - SealSize;
            int secretSize = sealStart - secretStart;
            if (secretSize < BlockSize || secretSize % BlockSize != 0)
                return null;

            for (int i = 0; i < Mark.Length; i++)
            {
                if (data[i] != Mark[i])
                    return null;
            }

            var randomKey = new byte[KeySize];
            var startBlock = new byte[BlockSize];
            Buffer.BlockCopy(data, Mark.Length, randomKey, 0, KeySize);
            Buffer.BlockCopy(data, Mark.Length + KeySize, startBlock, 0, BlockSize);

            // Check the seal first. It breaks if the file was changed or the PC is different.
            byte[] seal = MakeSeal(data, sealStart, randomKey, hardwareText);
            int difference = 0;
            for (int i = 0; i < SealSize; i++)
                difference |= seal[i] ^ data[sealStart + i];
            if (difference != 0)
                return null;

            using (AesManaged aes = MakeAes(randomKey, startBlock, hardwareText))
            using (ICryptoTransform decryptor = aes.CreateDecryptor())
                return Encoding.UTF8.GetString(decryptor.TransformFinalBlock(data, secretStart, secretSize));
        }

        static AesManaged MakeAes(byte[] randomKey, byte[] startBlock, string hardwareText)
        {
            return new AesManaged
            {
                KeySize = 256,
                Mode = CipherMode.CBC,
                Padding = PaddingMode.PKCS7,
                Key = MakeKey(randomKey, "encrypt", hardwareText),
                IV = startBlock
            };
        }

        static byte[] MakeSeal(byte[] data, int size, byte[] randomKey, string hardwareText)
        {
            using (var hmac = new HMACSHA256(MakeKey(randomKey, "seal", hardwareText)))
                return hmac.ComputeHash(data, 0, size);
        }

        // Mixes the random key with the hardware. Each job gets its own key.
        static byte[] MakeKey(byte[] randomKey, string job, string hardwareText)
        {
            using (var hmac = new HMACSHA256(randomKey))
                return hmac.ComputeHash(Encoding.UTF8.GetBytes(job + "|" + hardwareText));
        }
    }
}
#endif

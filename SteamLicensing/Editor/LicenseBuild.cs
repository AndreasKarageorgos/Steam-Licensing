using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace SteamLicensing
{
    // Makes the signed file list after every release build.
    public sealed class LicenseBuild : IPreprocessBuildWithReport, IPostprocessBuildWithReport
    {
        static readonly string[] CodeTypes = { ".dll", ".so" };

        // Kept outside the project so it never ends up in your public source.
        static string KeyPath
        {
            get
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                return Path.Combine(home, ".steamlicensing", "files.key");
            }
        }

        public int callbackOrder
        {
            get { return 1000; }
        }

        [MenuItem("Tools/Steam Licensing/Copy File Key")]
        static void CopyFileKey()
        {
            string folder = Path.GetDirectoryName(KeyPath);
            Directory.CreateDirectory(folder);
            MakePrivate(folder, "700");

            if (!File.Exists(KeyPath))
            {
                using (var rsa = new RSACryptoServiceProvider(2048))
                    File.WriteAllText(KeyPath, rsa.ToXmlString(true));
            }
            MakePrivate(KeyPath, "600");

            EditorGUIUtility.systemCopyBuffer = ReadPublicKey();
            Debug.Log("[SteamLicense] Key copied. Paste it in FilesKey in LicenseSettings.cs.\n" +
                "Back up this private file and never share it: " + KeyPath);
        }

        // Linux and macOS let other users read new files, so close them. Windows already does this.
        static void MakePrivate(string path, string mode)
        {
            if (Path.DirectorySeparatorChar != '/')
                return;

            try
            {
                var info = new System.Diagnostics.ProcessStartInfo("chmod", mode + " \"" + path + "\"") { UseShellExecute = false };
                using (var process = System.Diagnostics.Process.Start(info))
                {
                    process.WaitForExit();
                    if (process.ExitCode == 0)
                        return;
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
            Debug.LogWarning("[SteamLicense] Other users on this PC may be able to read " + path);
        }

        static string ReadPublicKey()
        {
            using (var rsa = new RSACryptoServiceProvider())
            {
                rsa.FromXmlString(File.ReadAllText(KeyPath));
                return Convert.ToBase64String(rsa.ExportParameters(false).Modulus);
            }
        }

        static bool NeedsList(BuildReport report)
        {
            BuildTarget target = report.summary.platform;
            bool isSupported = target == BuildTarget.StandaloneWindows || target == BuildTarget.StandaloneWindows64 ||
                target == BuildTarget.StandaloneLinux64;
            return isSupported && !IsTestBuild(report) && LicenseSettings.FileCheck != FileCheckMode.Off;
        }

        static bool IsTestBuild(BuildReport report)
        {
            return (report.summary.options & BuildOptions.Development) != 0;
        }

        // Stop early, before the long build starts.
        public void OnPreprocessBuild(BuildReport report)
        {
            if (LicenseSettings.GameAppId == 480 && !IsTestBuild(report))
                Debug.LogWarning("[SteamLicense] GameAppId is still 480. This build will close itself.");

            if (NeedsList(report) && (!File.Exists(KeyPath) || ReadPublicKey() != LicenseSettings.FilesKey))
                throw new BuildFailedException("[SteamLicense] FilesKey is missing or wrong. Use Tools > Steam Licensing > Copy File Key.");
        }

        public void OnPostprocessBuild(BuildReport report)
        {
            if (!NeedsList(report))
                return;

            string game = report.summary.outputPath;
            string root = Path.GetDirectoryName(Path.GetFullPath(game));
            string data = Path.Combine(root, Path.GetFileNameWithoutExtension(game) + "_Data");
            WriteList(root, data, LicenseSettings.FileCheck, File.ReadAllText(KeyPath));
        }

        public static void WriteList(string root, string data, FileCheckMode mode, string privateKey)
        {
            string listPath = Path.Combine(data, FileChecker.ListName);
            var files = new List<string>(Directory.GetFiles(root).Where(IsCode));

            string mono = Path.Combine(root, "MonoBleedingEdge");
            if (Directory.Exists(mono))
                files.AddRange(Directory.GetFiles(mono, "*", SearchOption.AllDirectories).Where(IsCode));

            files.AddRange(Directory.GetFiles(data, "*", SearchOption.AllDirectories)
                .Where(file => file != listPath && (mode == FileCheckMode.AllFiles || IsCode(file))));

            var text = new StringBuilder();
            text.Append("app|").Append(LicenseSettings.GameAppId).Append('\n');
            text.Append("built|").Append(DateTimeOffset.UtcNow.ToUnixTimeSeconds()).Append('\n');
            foreach (string file in files.OrderBy(file => file, StringComparer.Ordinal))
            {
                string name = file.Substring(root.Length + 1).Replace('\\', '/');
                text.Append(LicenseCrypto.HashFile(file)).Append('|').Append(name).Append('\n');
            }

            using (var rsa = new RSACryptoServiceProvider())
            using (var sha = new SHA256Managed())
            {
                rsa.FromXmlString(privateKey);
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text.ToString()));
                byte[] signature = rsa.SignHash(hash, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                text.Append(FileChecker.SignatureMark).Append(Convert.ToBase64String(signature)).Append('\n');
            }

            File.WriteAllText(listPath, text.ToString());
            Debug.Log("[SteamLicense] Signed " + files.Count + " files.");
        }

        static bool IsCode(string file)
        {
            return CodeTypes.Contains(Path.GetExtension(file).ToLowerInvariant()) ||
                Path.GetFileName(file) == "global-metadata.dat";
        }
    }
}

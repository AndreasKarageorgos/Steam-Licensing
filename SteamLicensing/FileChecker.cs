using System;
using System.IO;
using System.Threading.Tasks;

namespace SteamLicensing
{
    // Compares the game files with the signed list made at build time.
    public static class FileChecker
    {
        public const string ListName = "license.files";
        public const string SignatureMark = "signature|";

        static Task<LicenseResult> job;
        static long builtAt;

        // The day this build was made. Older tickets do not work with it.
        public static DateTime BuiltAt
        {
            get { return DateTimeOffset.FromUnixTimeSeconds(builtAt).UtcDateTime; }
        }

        public static LicenseResult Result
        {
            get
            {
                if (job == null)
                    return LicenseResult.Valid;
                if (!job.IsCompleted)
                    return LicenseResult.Waiting;
                return job.IsFaulted ? LicenseResult.FilesChanged : job.Result;
            }
        }

        public static void Reset()
        {
            job = null;
            builtAt = 0;
        }

        // Runs in the background so the game does not freeze.
        public static void Begin(string dataFolder, string key, uint appId)
        {
            job = Task.Run(() => Compare(dataFolder, key, appId));
        }

        static LicenseResult Compare(string dataFolder, string key, uint appId)
        {
            string text = File.ReadAllText(Path.Combine(dataFolder, ListName));
            int mark = text.LastIndexOf(SignatureMark, StringComparison.Ordinal);
            if (mark < 0)
                return LicenseResult.FilesChanged;

            string body = text.Substring(0, mark);
            if (!LicenseCrypto.IsSigned(key, body, text.Substring(mark + SignatureMark.Length).Trim()))
                return LicenseResult.FilesChanged;

            string[] lines = body.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (lines[0] != "app|" + appId)
                return LicenseResult.FilesChanged;

            builtAt = long.Parse(lines[1].Substring("built|".Length));
            string root = Path.GetDirectoryName(Path.GetFullPath(dataFolder));

            for (int i = 2; i < lines.Length; i++)
            {
                int split = lines[i].IndexOf('|');
                string path = Path.Combine(root, lines[i].Substring(split + 1));
                if (!File.Exists(path) || LicenseCrypto.HashFile(path) != lines[i].Substring(0, split))
                    return LicenseResult.FilesChanged;
            }

            // The PC clock can not be older than the game itself.
            return DateTime.UtcNow < BuiltAt.AddDays(-1) ? LicenseResult.ClockWrong : LicenseResult.Valid;
        }
    }
}

#if UNITY_STANDALONE
using System;
using System.Collections;
using System.IO;
using Steamworks;
using UnityEngine;
using UnityEngine.Networking;

namespace SteamLicensing
{
    // Asks your server for a signed pass.
    public static class OnlineLicense
    {
        // Must match the name in server.js.
        const string TicketName = "SteamLicensing";
        const int TimeoutSeconds = 10;

        [Serializable]
        class Question
        {
            public string appId;
            public string ticket;
            public string code;
            public string device;
        }

        [Serializable]
        class Answer
        {
            public string pass;
            public string signature;
            public bool denied = false;
            public bool banned = false;
        }

        static Answer current;
        static float receivedAt;
        static bool isFromServer;
        static bool isDenied;
        static bool isBanned;

        // True when the last try got an answer from the server.
        public static bool IsUpToDate { get; private set; }

        static string SavePath
        {
            get { return Path.Combine(Application.persistentDataPath, "license.pass"); }
        }

        // A code for this PC. It is scrambled, so the server never sees the real one.
        static string Device
        {
            get { return LicenseCrypto.HashText(LicenseSettings.GameAppId + "|" + SystemInfo.deviceUniqueIdentifier); }
        }

        public static void Reset()
        {
            current = null;
            isFromServer = false;
            isDenied = false;
            IsUpToDate = false;
        }

        public static LicenseResult Check(ulong steamId)
        {
            if (LicenseSettings.Mode == LicenseMode.Offline)
                return LicenseResult.Valid;

            if (isDenied)
                return isBanned ? LicenseResult.Banned : LicenseResult.Denied;

            if (current == null || !LicenseCrypto.IsSigned(LicenseSettings.ServerKey, current.pass, current.signature))
                return LicenseResult.NeedsInternet;

            // steam id | app id | code | time | device
            string[] parts = current.pass.Split('|');

            // A pass from another PC does not count, so ask the server for a new one.
            if (parts.Length != 5 || parts[4] != Device)
                return LicenseResult.NeedsInternet;
            if (parts[1] != LicenseSettings.GameAppId.ToString())
                return LicenseResult.WrongGame;
            if (parts[0] != steamId.ToString())
                return LicenseResult.WrongUser;

            if (LicenseSettings.Mode == LicenseMode.AlwaysOnline)
            {
                float limit = (LicenseSettings.RecheckMinutes + LicenseSettings.ExtraMinutes) * 60f;
                bool isFresh = isFromServer && Time.realtimeSinceStartup - receivedAt < limit;
                return isFresh ? LicenseResult.Valid : LicenseResult.NeedsInternet;
            }

            DateTime issued = DateTimeOffset.FromUnixTimeSeconds(long.Parse(parts[3])).UtcDateTime;
            if (DateTime.UtcNow < issued.AddDays(-1))
                return LicenseResult.ClockWrong;
            return DateTime.UtcNow < issued.AddDays(LicenseSettings.OfflineDays) ? LicenseResult.Valid : LicenseResult.NeedsInternet;
        }

        public static void LoadSaved()
        {
            if (LicenseSettings.Mode != LicenseMode.OnlineSometimes || !File.Exists(SavePath))
                return;

            string[] lines = File.ReadAllLines(SavePath);
            if (lines.Length == 2)
                current = new Answer { pass = lines[0], signature = lines[1] };
        }

        public static IEnumerator Refresh()
        {
            IsUpToDate = false;
            string ticket = null;
            bool isDone = false;
            HAuthTicket handle = HAuthTicket.Invalid;

            using (Callback<GetTicketForWebApiResponse_t>.Create(answer =>
            {
                if (answer.m_hAuthTicket != handle)
                    return;
                isDone = true;
                if (answer.m_eResult == EResult.k_EResultOK)
                    ticket = LicenseCrypto.ToHex(answer.m_rgubTicket, answer.m_cubTicket);
            }))
            {
                handle = SteamUser.GetAuthTicketForWebApi(TicketName);
                float stopAt = Time.realtimeSinceStartup + TimeoutSeconds;
                while (!isDone && Time.realtimeSinceStartup < stopAt)
                    yield return null;
            }

            if (ticket != null)
            {
                string code = LicenseCrypto.RandomCode();
                string json = JsonUtility.ToJson(new Question
                {
                    appId = LicenseSettings.GameAppId.ToString(),
                    ticket = ticket,
                    code = code,
                    device = Device
                });

                using (UnityWebRequest web = UnityWebRequest.Post(LicenseSettings.ServerUrl, json, "application/json"))
                {
                    web.timeout = TimeoutSeconds;
                    yield return web.SendWebRequest();
                    ReadAnswer(web.responseCode, web.downloadHandler.text, code);
                }
            }

            if (handle != HAuthTicket.Invalid)
                SteamUser.CancelAuthTicket(handle);
        }

        static void ReadAnswer(long status, string json, string code)
        {
            // Anything else means the server has a problem, not the player.
            if (status != 200 && status != 403)
                return;

            Answer answer;
            try
            {
                answer = JsonUtility.FromJson<Answer>(json);
            }
            catch (ArgumentException)
            {
                return;
            }

            if (answer == null)
                return;

            if (status == 403)
            {
                if (!answer.denied)
                    return;
                isDenied = true;
                isBanned = answer.banned;
                IsUpToDate = true;
                current = null;
                File.Delete(SavePath);
                return;
            }

            // The code is new every time, so an old answer can not be used again.
            if (!LicenseCrypto.IsSigned(LicenseSettings.ServerKey, answer.pass, answer.signature) ||
                answer.pass.Split('|')[2] != code)
                return;

            current = answer;
            receivedAt = Time.realtimeSinceStartup;
            isFromServer = true;
            isDenied = false;
            IsUpToDate = true;

            if (LicenseSettings.Mode == LicenseMode.OnlineSometimes)
                File.WriteAllLines(SavePath, new[] { answer.pass, answer.signature });
        }
    }
}
#endif

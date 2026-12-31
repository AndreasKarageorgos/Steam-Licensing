#if UNITY_STANDALONE
using System;
using System.Collections;
using Steamworks;
using UnityEngine;

namespace SteamLicensing
{
    // Starts by itself before the first scene. No need to add it to a scene.
    public sealed class SteamLicense : MonoBehaviour
    {
        // 480 is Valve's free test game. Everyone owns it.
        const uint TestAppId = 480;
        const float RetrySeconds = 10f;

        // Subscribe in Awake of your first scene.
        public static event Action OnPassed;
        public static event Action<LicenseResult> OnFailed;

        // Does a full check every time, so there is no saved answer to flip.
        // Use it after OnPassed, at moments like loading a save or starting a level.
        public static bool IsLicensed
        {
            get { return Check() == LicenseResult.Valid; }
        }

        public static LicenseResult Check()
        {
            // If anything breaks, treat it as a fail and not as a pass.
            try
            {
                LicenseResult result = CheckSetup();
                if (result == LicenseResult.Valid)
                    result = CheckTicket();
                if (result == LicenseResult.Valid)
                    result = OnlineLicense.Check(SteamUser.GetSteamID().m_SteamID);
                if (result == LicenseResult.Valid)
                    result = FileChecker.Result;
                return result;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return LicenseResult.Error;
            }
        }

        static bool IsTestRun
        {
            get
            {
                // Decided when the game is built, so it can not be changed later.
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                return true;
#else
                return false;
#endif
            }
        }

        static bool IsOnline
        {
            get { return LicenseSettings.Mode != LicenseMode.Offline; }
        }

        static bool UsesFileCheck
        {
            get
            {
                return LicenseSettings.FileCheck != FileCheckMode.Off && !IsTestRun &&
                    Application.platform != RuntimePlatform.OSXPlayer;
            }
        }

        static LicenseResult CheckSetup()
        {
            uint appId = LicenseSettings.GameAppId;
            if (appId == 0 || (appId == TestAppId && !IsTestRun))
                return LicenseResult.NotSetUp;
            if (IsOnline && (LicenseSettings.ServerUrl == "" || LicenseSettings.ServerKey == ""))
                return LicenseResult.NotSetUp;
            if (UsesFileCheck && LicenseSettings.FilesKey == "")
                return LicenseResult.NotSetUp;
            return LicenseResult.Valid;
        }

        static LicenseResult CheckTicket()
        {
            if (!SteamManager.Initialized)
                return LicenseResult.SteamNotRunning;

            byte[] data = GetTicket(out int size);
            if (size == 0)
                return LicenseResult.NoTicket;

            // A fake Steam fails here. It can not sign like Valve.
            SteamTicket ticket = SteamTicket.Read(data, size);
            if (ticket == null)
                return LicenseResult.FakeTicket;

            if (ticket.AppId != LicenseSettings.GameAppId)
                return LicenseResult.WrongGame;

            // The owner can be a family member who shares the game.
            if (ticket.SteamId != SteamUser.GetSteamID().m_SteamID &&
                ticket.SteamId != SteamApps.GetAppOwner().m_SteamID)
                return LicenseResult.WrongUser;

            // Old tickets are refused, so a shared copy stops working.
            if (ticket.Expires < DateTime.UtcNow || ticket.Expires < FileChecker.BuiltAt)
                return LicenseResult.Expired;

            return SteamApps.BIsSubscribed() ? LicenseResult.Valid : LicenseResult.NotOwned;
        }

        static byte[] GetTicket(out int size)
        {
            var data = new byte[Constants.k_nCubTicketMaxLength];
            var identity = new SteamNetworkingIdentity();
            HAuthTicket handle = SteamUser.GetAuthSessionTicket(data, data.Length, out uint written, ref identity);

            if (handle == HAuthTicket.Invalid)
            {
                size = 0;
                return data;
            }

            // We already have a copy, so Steam can close it.
            SteamUser.CancelAuthTicket(handle);
            size = (int)written;
            return data;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetAll()
        {
            OnPassed = null;
            OnFailed = null;
            OnlineLicense.Reset();
            FileChecker.Reset();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Begin()
        {
            // A dedicated server has no Steam user to check.
#if !UNITY_SERVER
            if (!IsTestRun && StartedOutsideSteam())
            {
                Application.Quit();
                return;
            }

            var holder = new GameObject("SteamLicense");
            DontDestroyOnLoad(holder);
            holder.AddComponent<SteamLicense>();
#endif
        }

        // Steam opens the game again if it was not started from Steam.
        static bool StartedOutsideSteam()
        {
            try
            {
                return SteamAPI.RestartAppIfNecessary(new AppId_t(LicenseSettings.GameAppId));
            }
            catch (DllNotFoundException)
            {
                return true;
            }
        }

        IEnumerator Start()
        {
            if (UsesFileCheck)
                FileChecker.Begin(Application.dataPath, LicenseSettings.FilesKey, LicenseSettings.GameAppId);

            Try(OnlineLicense.LoadSaved);
            bool canAskServer = IsOnline && CheckSetup() == LicenseResult.Valid && SteamManager.Initialized;
            if (canAskServer)
                yield return Safe(OnlineLicense.Refresh());

            // Steam can be slow right after launch, so give it a moment.
            LicenseResult result = Check();
            float stopAt = Time.realtimeSinceStartup + RetrySeconds;
            while (result == LicenseResult.Waiting ||
                (result != LicenseResult.Valid && Time.realtimeSinceStartup < stopAt))
            {
                // Go slower after a no, or the server will make this player wait.
                bool isRefused = result == LicenseResult.Denied || result == LicenseResult.Banned;
                yield return new WaitForSecondsRealtime(isRefused ? 4f : 1f);
                if (isRefused || result == LicenseResult.NeedsInternet)
                    yield return Safe(OnlineLicense.Refresh());
                result = Check();
            }

            if (result != LicenseResult.Valid)
            {
                Fail(result);
                yield break;
            }

            Debug.Log("[SteamLicense] Valid");
            // An error in your own code must not stop the checks that come later.
            Try(() => OnPassed?.Invoke());

            if (LicenseSettings.Mode == LicenseMode.AlwaysOnline)
                yield return StayOnline(SteamUser.GetSteamID().m_SteamID);
        }

        IEnumerator StayOnline(ulong steamId)
        {
            while (true)
            {
                yield return new WaitForSecondsRealtime(LicenseSettings.RecheckMinutes * 60f);
                yield return Safe(OnlineLicense.Refresh());

                // Keep trying every 30 seconds while the player has extra time left.
                float stopAt = Time.realtimeSinceStartup + LicenseSettings.ExtraMinutes * 60f;
                while (!OnlineLicense.IsUpToDate && Time.realtimeSinceStartup < stopAt)
                {
                    yield return new WaitForSecondsRealtime(30f);
                    yield return Safe(OnlineLicense.Refresh());
                }

                LicenseResult result = OnlineLicense.IsUpToDate ? OnlineLicense.Check(steamId) : LicenseResult.NeedsInternet;
                if (result != LicenseResult.Valid)
                {
                    Fail(result);
                    yield break;
                }
            }
        }

        static void Fail(LicenseResult result)
        {
            Debug.LogError("[SteamLicense] Failed: " + result);

            // Ask Steam to repair the files next time.
            if (result == LicenseResult.FilesChanged)
                Try(() => SteamApps.MarkContentCorrupt(false));

            Try(() => OnFailed?.Invoke(result));

            if (LicenseSettings.QuitOnFail)
                Application.Quit();
        }

        static void Try(Action action)
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }

        // An error inside must not stop the check that comes after it.
        static IEnumerator Safe(IEnumerator steps)
        {
            while (true)
            {
                object step;
                try
                {
                    if (!steps.MoveNext())
                        yield break;
                    step = steps.Current;
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                    yield break;
                }
                yield return step;
            }
        }
    }
}
#endif

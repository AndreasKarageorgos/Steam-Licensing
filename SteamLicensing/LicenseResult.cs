namespace SteamLicensing
{
    public enum LicenseResult
    {
        Valid,
        Waiting,
        NotSetUp,
        SteamNotRunning,
        NoTicket,
        FakeTicket,
        WrongGame,
        WrongUser,
        Expired,
        NotOwned,
        NeedsInternet,
        Denied,
        Banned,
        FilesChanged,
        ClockWrong,
        Error
    }
}

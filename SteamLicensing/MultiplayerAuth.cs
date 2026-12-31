#if UNITY_STANDALONE
using System;
using Steamworks;

namespace SteamLicensing
{
    // Lets a host or game server check every player who joins.
    // Works with any networking library. You only send the ticket bytes.
    public sealed class MultiplayerAuth : IDisposable
    {
        // Can also come later in the match, so kick the player any time it says false.
        public event Action<CSteamID, bool> OnPlayerChecked;

        readonly bool isDedicatedServer;
        readonly Callback<ValidateAuthTicketResponse_t> onChecked;
        Callback<GetAuthSessionTicketResponse_t> onTicket;
        HAuthTicket myTicket = HAuthTicket.Invalid;

        // Use true only on a dedicated server that runs SteamGameServer.
        public MultiplayerAuth(bool isDedicatedServer = false)
        {
            this.isDedicatedServer = isDedicatedServer;
            onChecked = isDedicatedServer
                ? Callback<ValidateAuthTicketResponse_t>.CreateGameServer(Answer)
                : Callback<ValidateAuthTicketResponse_t>.Create(Answer);
        }

        // Player: get a ticket for this host, then send the bytes to it.
        // You get null if Steam could not make one.
        public void GetTicket(CSteamID host, Action<byte[]> onReady)
        {
            Leave();

            var data = new byte[Constants.k_nCubTicketMaxLength];
            var identity = new SteamNetworkingIdentity();
            identity.SetSteamID(host);

            uint size = 0;
            onTicket = Callback<GetAuthSessionTicketResponse_t>.Create(answer =>
            {
                if (answer.m_hAuthTicket != myTicket)
                    return;

                if (answer.m_eResult != EResult.k_EResultOK)
                {
                    onReady(null);
                    return;
                }

                var ticket = new byte[size];
                Buffer.BlockCopy(data, 0, ticket, 0, ticket.Length);
                onReady(ticket);
            });

            myTicket = SteamUser.GetAuthSessionTicket(data, data.Length, out size, ref identity);
            if (myTicket == HAuthTicket.Invalid)
                onReady(null);
        }

        // Host: check a player. False means refuse now, true means wait for OnPlayerChecked.
        // When it is false, disconnect whoever sent the ticket and not the Steam ID.
        // Anyone can claim to be another player.
        public bool CheckPlayer(CSteamID player, byte[] ticket)
        {
            if (ticket == null || ticket.Length > Constants.k_nCubTicketMaxLength)
                return false;

            SteamTicket signed = SteamTicket.Read(ticket, ticket.Length);
            if (signed == null || signed.AppId != LicenseSettings.GameAppId)
                return false;

            EBeginAuthSessionResult result = isDedicatedServer
                ? SteamGameServer.BeginAuthSession(ticket, ticket.Length, player)
                : SteamUser.BeginAuthSession(ticket, ticket.Length, player);
            return result == EBeginAuthSessionResult.k_EBeginAuthSessionResultOK;
        }

        // Host: call this when a player leaves. Only for players who got true from CheckPlayer.
        public void PlayerLeft(CSteamID player)
        {
            if (isDedicatedServer)
                SteamGameServer.EndAuthSession(player);
            else
                SteamUser.EndAuthSession(player);
        }

        // Player: call this when you leave the match.
        public void Leave()
        {
            onTicket?.Dispose();
            onTicket = null;

            if (myTicket != HAuthTicket.Invalid)
                SteamUser.CancelAuthTicket(myTicket);
            myTicket = HAuthTicket.Invalid;
        }

        public void Dispose()
        {
            Leave();
            onChecked.Dispose();
        }

        void Answer(ValidateAuthTicketResponse_t answer)
        {
            OnPlayerChecked?.Invoke(answer.m_SteamID, answer.m_eAuthSessionResponse == EAuthSessionResponse.k_EAuthSessionResponseOK);
        }
    }
}
#endif

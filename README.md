# Steam Licensing for Unity

Checks that a player really owns your game on Steam. A fake Steam can say yes, but it can not copy Valve's signature. This checks that signature.

Works on Windows, Linux and macOS.

## Contents

1. [What you need](#1)
2. [Add it to your game](#2)
3. [Change it for your game](#3)
4. [Set up the Node.js server](#4)
    * [HTTPS with Cloudflare Tunnel](#cloudflare)
    * [HTTPS with Caddy](#caddy)
5. [Add more games](#5)
6. [Multiplayer](#6)
7. [File check](#7)
8. [Before you release](#8)
9. [Fix problems](#9)

<a id="1"></a>
## 1. What you need

* Unity with [Steamworks.NET](https://github.com/rlabrecque/Steamworks.NET) and [SteamManager.cs](https://github.com/rlabrecque/SteamManager).
* Your Steam App ID.
* Only for the online modes: a Linux server, a domain name and a Steamworks publisher key.

<a id="2"></a>
## 2. Add it to your game

1. Add Steamworks.NET and `SteamManager.cs` first. Without them Unity shows errors.
2. In Unity open `Assets > Import Package > Custom Package` and pick `SteamLicensing.unitypackage`. You can also copy the `SteamLicensing` folder into `Assets`.
3. Open `LicenseSettings.cs` and change `GameAppId` from 480 to your App ID.
4. Open `steam_appid.txt` in your project folder, next to `Assets`, and write the same App ID there.
5. Restart Unity, so Steam sees the new App ID.
6. Start Steam with an account that owns the game, then press Play.

You should see `[SteamLicense] Valid` in the Console. It starts by itself, so you do not add anything to a scene.

No App ID yet? Keep 480 in both places. That is Valve's test game. It works in the Editor and in development builds, but a release build with 480 closes itself.

**Updating to a new version:** untick `LicenseSettings.cs` in the import window, so you keep your own settings. If you use the server, update `server.js` too.

<a id="3"></a>
## 3. Change it for your game

All game settings are in `LicenseSettings.cs`. You do not need to touch the other files.

### Pick a mode

* `Offline`: no internet and no server needed. Good for single player.
* `OnlineSometimes`: needs internet once every few days. Good for single player with stronger protection.
* `AlwaysOnline`: needs internet while playing. Good for online games.

Steam must be running in every mode.

In the online modes a pass works only on the PC that asked for it. In `OnlineSometimes` the pass is saved on the PC in `license.pass`, encrypted with AES 256. The key is a new random key mixed with the hardware of that PC, so a copied file does not open anywhere else. After a new PC, processor, mainboard or system, the player needs to go online once. The game sends a scrambled code of the PC to your server for this. The server does not save it, but mention it in your privacy policy.

### Example: single player, no server

```csharp
public static readonly uint GameAppId = 123456;
public static readonly LicenseMode Mode = LicenseMode.Offline;
```

### Example: single player, online once every 14 days

```csharp
public static readonly uint GameAppId = 123456;
public static readonly LicenseMode Mode = LicenseMode.OnlineSometimes;
public static readonly string ServerUrl = "https://license.mygame.com/check";
public static readonly string ServerKey = "paste the key from the server here";
public static readonly int OfflineDays = 14;
```

### Example: online game

```csharp
public static readonly uint GameAppId = 123456;
public static readonly LicenseMode Mode = LicenseMode.AlwaysOnline;
public static readonly string ServerUrl = "https://license.mygame.com/check";
public static readonly string ServerKey = "paste the key from the server here";
public static readonly int RecheckMinutes = 15;
public static readonly int ExtraMinutes = 10;
```

`RecheckMinutes` is the time between checks. `ExtraMinutes` is how much longer a player can play after the connection drops.

### Show your own message

By default the game closes when the check fails. To show a message first, set this in `LicenseSettings.cs`:

```csharp
public static readonly bool QuitOnFail = false;
```

Then add this script to an object in your first scene. It opens the game only when the check passes.

```csharp
using SteamLicensing;
using UnityEngine;
using UnityEngine.SceneManagement;

public class LicenseScreen : MonoBehaviour
{
    public GameObject errorMessage;
    public string gameScene = "MainMenu";

    void Awake()
    {
        DontDestroyOnLoad(gameObject);
        SteamLicense.OnPassed += OpenGame;
        SteamLicense.OnFailed += ShowError;
    }

    void OpenGame()
    {
        SceneManager.LoadScene(gameScene);
    }

    void ShowError(LicenseResult reason)
    {
        Debug.Log(reason);
        Time.timeScale = 0f;
        errorMessage.SetActive(true);
    }
}
```

1. Put the message, with its Canvas, under the object that has this script, and turn the message off.
2. Drag the message into `errorMessage` and write the name of your next scene in `gameScene`.
3. Add a Quit button to the message. The script stays alive in every scene, so it also shows the message if an online check fails later.
4. Use the first scene only for this, and do not load it again.

### Check again at important moments

One check is easy to remove. A few checks in different places are harder. Use this after `OnPassed`, for example when the player loads a save or starts a level.

```csharp
if (!SteamLicense.IsLicensed)
    return;
```

Do not call it every frame, because it does a full check each time.

<a id="4"></a>
## 4. Set up the Node.js server

Skip this part if you use `Offline`.

The server asks Steam if a player owns your game. It must run on your own server and never inside your game, because it uses your secret publisher key. These steps are for Ubuntu or Debian.

### Step 1: get your publisher key

You must be an administrator of your Steamworks account.

1. Open the Steamworks partner site and go to `Users & Permissions`, then `Manage Groups`.
2. Create a group and make sure your game is in it.
3. Press `Create WebAPI Key`, choose the general permission and save.
4. Copy the key. Valve also lets you lock it to your server's IP address, which is a good idea.

### Step 2: install Node.js

1. Get Node.js 24 from [nodejs.org](https://nodejs.org/en/download) on your server.
2. Type `node` and press Enter. It shows the version. Type `.exit` to leave.

You do not need to install any packages.

### Step 3: make the server key

1. Download `server.js` from the page where you got this package. In the source code it is in the `Server~` folder. It is not inside the `.unitypackage`, because Unity skips that folder.
2. Copy it to your server, for example to `/home/myname/license`.
3. On the server, run:

```
cd /home/myname/license
node server.js makekey
```

4. Copy the long key it prints into `ServerKey` in `LicenseSettings.cs`. This key is safe to share.

### Step 4: fill in your options

The last command also made a file named `server.env`. Open it:

```
nano ~/.steamlicensing/server.env
```

Fill in these two lines and save. For more games see [Add more games](#5).

```
STEAM_PUBLISHER_KEY=your publisher key
STEAM_APP_IDS=123456
```

You can change the other options now or later:

* `BLOCK_BANNED`: `none` lets banned players play, `game` refuses players banned from your game, `vac` refuses VAC banned players, `all` refuses both.
* `REQUESTS_PER_MINUTE`: limit for each IP address, for all games together.
* `PASSES_PER_HOUR`: limit for each Steam account in each game. Raise it if `RecheckMinutes` is under 5.
* `BAD_TICKETS_PER_HOUR`: after this many fake tickets, an IP address must wait up to an hour.
* `STEAM_CALLS_PER_DAY`: stops before Steam's daily limit. Games with the same publisher key share it. Each check uses at least two calls.
* `HOST` and `PORT`: where the server listens. Leave them as they are if you follow this guide.
* `TRUSTED_PROXY`: only if your proxy runs on another machine.

Restart the server after every change.

### Step 5: try it

```
node server.js
```

It should say `License server is running on 127.0.0.1 port 8080` and list your games. Press Ctrl and C to stop it.

### Step 6: keep it running

This starts the server again after a crash or a reboot.

1. Find where Node.js is with `which node`.
2. Create a service file with `sudo nano /etc/systemd/system/steamlicense.service`.
3. Paste this. Change `myname` in all three places, and change `/usr/bin/node` if step 1 showed another path.

```
[Unit]
Description=Steam license server
After=network.target

[Service]
User=myname
WorkingDirectory=/home/myname/license
ExecStart=/usr/bin/node server.js
Restart=always
RestartSec=5
NoNewPrivileges=true
PrivateTmp=true
PrivateDevices=true
ProtectSystem=strict
ReadWritePaths=/home/myname/.steamlicensing

[Install]
WantedBy=default.target
```

4. Start it:

```
sudo systemctl enable steamlicense
sudo systemctl start steamlicense
sudo systemctl status steamlicense
```

After you change `server.env`, run `sudo systemctl restart steamlicense`.

### Step 7: add HTTPS

Pick one of these. You do not need both.

* **Cloudflare Tunnel**: no open ports, and your server's IP address stays hidden. Your domain must be on Cloudflare.
* **Caddy**: no Cloudflare account needed. You must open two ports.

<a id="cloudflare"></a>
#### Option A: Cloudflare Tunnel

1. Make a free account on [Cloudflare](https://dash.cloudflare.com) and add your domain to it.
2. In the dashboard open `Networking > Tunnels` and create a tunnel, for example with the name `steamlicense`.
3. Choose your server's system. Cloudflare shows the commands that install `cloudflared` and connect it. Run them on your server. They hold a secret token, so never share them.
4. Wait until the dashboard shows that the tunnel is connected.
5. Open the tunnel, then under `Routes` press `Add route` and choose `Published application`.
6. For the hostname write `license` and pick your domain. This makes `license.mygame.com`.
7. For the service URL write `http://127.0.0.1:8080` and save.
8. Open `https://license.mygame.com/check` in your browser. An empty answer that looks like `{}` means it works.

Keep all ports for this server closed in your firewall. The tunnel only needs to connect out.

Leave these Cloudflare features off for this address, because a game can not pass them and players would be locked out:

* Access login pages.
* Under Attack mode and other checks that ask the visitor to prove they are human.
* `Remove visitor IP headers`. With this on, all players share one limit.

If a menu has moved, see the [Cloudflare guide](https://developers.cloudflare.com/tunnel/setup).

<a id="caddy"></a>
#### Option B: Caddy

[Caddy](https://caddyserver.com/docs/install) gets a free certificate for you.

1. Point your domain, for example `license.mygame.com`, to your server's IP address.
2. Open ports 80 and 443 in your firewall. Keep 8080 closed.
3. Install Caddy, then open its config with `sudo nano /etc/caddy/Caddyfile` and replace everything with this:

```
license.mygame.com {
    reverse_proxy 127.0.0.1:8080
}
```

4. Run `sudo systemctl reload caddy`.
5. Open `https://license.mygame.com/check` in your browser. An empty answer that looks like `{}` means it works.

If you use another proxy, make sure it passes on the player's IP address. The server warns you if it does not.

### Step 8: connect your game

1. Set `ServerUrl` to `https://license.mygame.com/check`.
2. Check that `ServerKey` has the key from step 3.
3. Set `Mode` to `OnlineSometimes` or `AlwaysOnline`.
4. Press Play. You should see `[SteamLicense] Valid`.

This needs your real App ID. It does not work with 480, because your publisher key only covers your own games.

<a id="5"></a>
## 5. Add more games

One server works for all your games. You do not need a second server, a second domain or a second `ServerKey`. Games in `Offline` mode need none of this.

### On the server

1. Make sure the new game is in the same publisher key group in Steamworks.
2. Open `server.env` and add its App ID:

```
STEAM_APP_IDS=123456,222222,333333
```

3. Run `sudo systemctl restart steamlicense`.

The server shows the list of games when it starts.

### In each game

Every game has its own copy of `LicenseSettings.cs`. Use the same `ServerUrl` and `ServerKey` in all of them, and change only `GameAppId`:

```csharp
// Game 1
public static readonly uint GameAppId = 123456;

// Game 2
public static readonly uint GameAppId = 222222;
```

Each game can still use its own `Mode`.

### Different rules for one game

Put its App ID at the end of the name:

```
BLOCK_BANNED=none
BLOCK_BANNED_222222=game
STEAM_PUBLISHER_KEY_333333=another publisher key
```

Here banned players are refused only in game 222222, and game 333333 uses another publisher key. To remove a game, delete its App ID and its own rules, then restart the server.

<a id="6"></a>
## 6. Multiplayer

The host or game server can check every player who joins. This works in every mode and with any networking library. You send the ticket bytes yourself. `SendToHost`, `Disconnect` and `Connection` come from your own networking code.

```csharp
// Player
auth = new MultiplayerAuth();
auth.GetTicket(hostSteamId, ticket => SendToHost(ticket));

// Host, once at the start
connections = new Dictionary<CSteamID, Connection>();
auth = new MultiplayerAuth();
auth.OnPlayerChecked += (player, isValid) =>
{
    if (!isValid && connections.TryGetValue(player, out Connection connection))
        Disconnect(connection);
};

// Host, when a ticket arrives from a connection
if (auth.CheckPlayer(player, ticket))
    connections[player] = sender;
else
    Disconnect(sender);
```

**Important:** when `CheckPlayer` is false, disconnect the connection that sent the ticket. Never kick by Steam ID there, because anyone can claim to be another player.

* The ticket can be null if Steam could not make one.
* Let a player in only after `OnPlayerChecked` says true.
* Call `PlayerLeft` when a player who passed `CheckPlayer` leaves, `Leave` when you leave, and `Dispose` when you are done.
* On a dedicated server use `new MultiplayerAuth(true)`. This is safer than a host on a player's PC.

<a id="7"></a>
## 7. File check

Optional. Finds changed game files in Windows and Linux release builds.

1. In Unity open `Tools > Steam Licensing > Copy File Key` and paste it into `FilesKey`.
2. Set `FileCheck` to `CodeOnly` or `AllFiles`. `AllFiles` is slow for big games.
3. Build your game. The rest happens by itself.

Do not change the files after the build. Leave this off if mods replace your game files.

<a id="8"></a>
## 8. Before you release

1. Change 480 to your own App ID.
2. Do not ship `steam_appid.txt`.
3. Never share the `.steamlicensing` folder in your user folder, on your PC or on your server, or your Cloudflare tunnel token. It holds your secret keys. Back it up.
4. Use IL2CPP. It makes your code harder to change.
5. Say on your store page if the game needs internet.
6. Test with an account that owns the game, one that does not, and with Steam in offline mode.

<a id="9"></a>
## 9. Fix problems

The Console and the player log show the reason after `[SteamLicense] Failed`.

* `NotSetUp`: `GameAppId` is still 480 in a release build, or `ServerUrl`, `ServerKey` or `FilesKey` is empty.
* `SteamNotRunning`: start Steam, and check that `steam_appid.txt` is there when you test in Unity.
* `WrongGame`: `GameAppId` and `steam_appid.txt` have different numbers. Restart Unity after you change them.
* `NoTicket`: Steam did not answer in time. Restart Steam.
* `FakeTicket`: the ticket is not signed by Valve.
* `WrongUser`: the ticket belongs to another account.
* `NotOwned`: this account does not own the game.
* `Expired`: the ticket is too old. Go online with Steam, and check the PC clock.
* `NeedsInternet`: the game could not reach your server, or `ServerKey` is wrong, or the App ID is not in `STEAM_APP_IDS`. Open `ServerUrl` in a browser, then look at the server with `sudo systemctl status steamlicense`. With Cloudflare, check that the tunnel is connected and that no human check is on.
* `Denied`: your server says this account does not own the game.
* `Banned`: the player is banned and `BLOCK_BANNED` is on.
* `FilesChanged`: a game file was changed. The player can verify the files in Steam.
* `ClockWrong`: the PC clock is wrong.
* `Error`: something broke. The full error is just above it in the log.

## Good to know

No check on a player's PC is unbreakable. Someone can still edit the game and remove it. For the best protection, use an online mode and keep part of your game on your server.

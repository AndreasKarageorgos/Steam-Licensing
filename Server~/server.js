// License server. Needs Node.js 24 and nothing else.
'use strict';

const crypto = require('crypto');
const fs = require('fs');
const http = require('http');
const net = require('net');
const os = require('os');
const path = require('path');

// Kept outside the project so your keys never end up in your public source.
const FOLDER = process.env.LICENSE_FOLDER || path.join(os.homedir(), '.steamlicensing');
const KEY_FILE = path.join(FOLDER, 'server.key');
const OPTIONS_FILE = path.join(FOLDER, 'server.env');
const USED_FILE = path.join(FOLDER, 'used.tickets');

// Must match the name in OnlineLicense.cs.
const TICKET_NAME = 'SteamLicensing';
const INVALID_TICKET = 101;
const BROKEN_TICKET = 3;
const MAX_BODY = 16 * 1024;
const MINUTE = 60 * 1000;
const HOUR = 60 * MINUTE;
const DAY = 24 * HOUR;

const OPTIONS_TEXT = `# Your Steamworks publisher Web API key. Never share it.
STEAM_PUBLISHER_KEY=

# The App IDs of your games. Use a comma between them: 111111,222222
STEAM_APP_IDS=

# Refuse banned players: none, game, vac or all
BLOCK_BANNED=none

# One game can have its own ban rule or publisher key. Add its App ID to the name:
# BLOCK_BANNED_222222=game
# STEAM_PUBLISHER_KEY_222222=

# Limits. Raise PASSES_PER_HOUR if you check players very often.
REQUESTS_PER_MINUTE=30
PASSES_PER_HOUR=20
BAD_TICKETS_PER_HOUR=10
STEAM_CALLS_PER_DAY=90000

# 127.0.0.1 means only a proxy on this machine can reach the server.
HOST=127.0.0.1
PORT=8080

# Only if your proxy runs on another machine. Write its IP address.
TRUSTED_PROXY=
`;

class SetupError extends Error {}
class PlayerError extends Error {
  constructor(status, data = {}) {
    super('refused');
    this.status = status;
    this.data = data;
  }
}

function makeKey() {
  fs.mkdirSync(FOLDER, { recursive: true, mode: 0o700 });
  if (!fs.existsSync(KEY_FILE)) {
    const { privateKey } = crypto.generateKeyPairSync('rsa', { modulusLength: 2048 });
    fs.writeFileSync(KEY_FILE, privateKey.export({ type: 'pkcs8', format: 'pem' }), { mode: 0o600, flag: 'wx' });
  }
  if (!fs.existsSync(OPTIONS_FILE)) fs.writeFileSync(OPTIONS_FILE, OPTIONS_TEXT, { mode: 0o600, flag: 'wx' });

  const publicKey = crypto.createPublicKey(fs.readFileSync(KEY_FILE));
  const key = Buffer.from(publicKey.export({ format: 'jwk' }).n, 'base64url').toString('base64');
  console.log(`Paste this in ServerKey in LicenseSettings.cs:\n${key}\n`);
  console.log(`Now fill in your options here: ${OPTIONS_FILE}`);
}

function readOptions() {
  if (fs.existsSync(OPTIONS_FILE)) process.loadEnvFile(OPTIONS_FILE);
  const env = process.env;

  const number = (name, normal, max = Number.MAX_SAFE_INTEGER) => {
    const value = env[name] ? Number(env[name]) : normal;
    if (!Number.isInteger(value) || value < 1 || value > max) throw new SetupError(`${name} is not a valid number.`);
    return value;
  };

  if (!fs.existsSync(KEY_FILE)) throw new SetupError('No key found. Run "node server.js makekey" first.');
  const games = readGames(env);

  // Plain HTTP is only for tests on this machine, because the publisher key is sent there.
  const steamUrl = env.STEAM_API_URL || 'https://partner.steam-api.com';
  const url = URL.canParse(steamUrl) ? new URL(steamUrl) : null;
  if (!url || (url.protocol !== 'https:' && !(url.protocol === 'http:' && url.hostname === '127.0.0.1'))) {
    throw new SetupError('STEAM_API_URL must start with https://');
  }

  return {
    games,
    steamUrl: url.origin,
    requestsPerMinute: number('REQUESTS_PER_MINUTE', 30),
    passesPerHour: number('PASSES_PER_HOUR', 20),
    badTicketsPerHour: number('BAD_TICKETS_PER_HOUR', 10),
    steamCallsPerDay: number('STEAM_CALLS_PER_DAY', 90000),
    host: env.HOST || '127.0.0.1',
    port: number('PORT', 8080, 65535),
    trustedProxy: env.TRUSTED_PROXY || '',
  };
}

// Makes a list of your games, each with its own rules.
function readGames(env) {
  const ids = (env.STEAM_APP_IDS || '').split(',').map((id) => id.trim()).filter(Boolean);
  if (ids.length === 0) throw new SetupError(`Set STEAM_APP_IDS in ${OPTIONS_FILE}`);

  const games = new Map();
  for (const appId of ids) {
    if (!/^[1-9]\d{0,9}$/.test(appId)) throw new SetupError(`"${appId}" in STEAM_APP_IDS is not an App ID.`);

    const steamKey = env[`STEAM_PUBLISHER_KEY_${appId}`] || env.STEAM_PUBLISHER_KEY;
    if (!steamKey) throw new SetupError(`Set STEAM_PUBLISHER_KEY in ${OPTIONS_FILE}`);

    const blockBanned = env[`BLOCK_BANNED_${appId}`] || env.BLOCK_BANNED || 'none';
    if (!['none', 'game', 'vac', 'all'].includes(blockBanned)) {
      throw new SetupError(`BLOCK_BANNED for ${appId} must be none, game, vac or all.`);
    }

    games.set(appId, {
      appId,
      steamKey,
      blockGameBan: blockBanned === 'game' || blockBanned === 'all',
      blockVacBan: blockBanned === 'vac' || blockBanned === 'all',
    });
  }

  // Find typing mistakes, so a rule is never skipped without you knowing.
  for (const name of Object.keys(env)) {
    const match = /^(?:BLOCK_BANNED|STEAM_PUBLISHER_KEY)_(.+)$/.exec(name);
    if (match && !games.has(match[1])) throw new SetupError(`${name} is for a game that is not in STEAM_APP_IDS.`);
  }
  return games;
}

// Counts how often something happens in a period of time.
class Limit {
  constructor(max, period) {
    this.max = max;
    this.period = period;
    this.counts = new Map();
  }

  isOver(name) {
    const now = Date.now();
    let entry = this.counts.get(name);
    if (!entry || now >= entry.end) {
      // Put it at the end, so the oldest entries stay first.
      this.counts.delete(name);
      entry = { count: 0, end: now + this.period };
      this.counts.set(name, entry);
    }
    entry.count++;
    return entry.count > this.max;
  }

  // Looks without counting.
  isFull(name) {
    const entry = this.counts.get(name);
    return entry !== undefined && Date.now() < entry.end && entry.count >= this.max;
  }

  clean() {
    const now = Date.now();
    for (const [name, entry] of this.counts) {
      if (now < entry.end) break;
      this.counts.delete(name);
    }
  }
}

// Remembers used tickets, also after a restart.
class UsedTickets {
  constructor() {
    this.tickets = new Map();
    if (!fs.existsSync(USED_FILE)) return;
    for (const line of fs.readFileSync(USED_FILE, 'utf8').split('\n')) {
      const [time, id] = line.split(' ');
      if (id && Number(time)) this.tickets.set(id, Number(time));
    }
  }

  static id(ticket) {
    return crypto.createHash('sha256').update(ticket).digest('hex');
  }

  // Returns false if the ticket was already there.
  add(ticket) {
    const id = UsedTickets.id(ticket);
    if (this.tickets.has(id)) return false;
    this.tickets.set(id, Date.now());
    return true;
  }

  remove(ticket) {
    this.tickets.delete(UsedTickets.id(ticket));
  }

  save(ticket) {
    const id = UsedTickets.id(ticket);
    try {
      fs.appendFileSync(USED_FILE, `${this.tickets.get(id)} ${id}\n`, { mode: 0o600 });
    } catch {
      console.error('Could not save a used ticket. Check the disk.');
    }
  }

  clean() {
    const oldest = Date.now() - DAY;
    for (const [id, time] of this.tickets) {
      if (time < oldest) this.tickets.delete(id);
    }
    try {
      const lines = [...this.tickets].map(([id, time]) => `${time} ${id}\n`);
      fs.writeFileSync(`${USED_FILE}.new`, lines.join(''), { mode: 0o600 });
      fs.renameSync(`${USED_FILE}.new`, USED_FILE);
    } catch {
      console.error('Could not clean the used tickets. Check the disk.');
    }
  }
}

function start() {
  const options = readOptions();
  const signKey = crypto.createPrivateKey(fs.readFileSync(KEY_FILE));
  const used = new UsedTickets();
  const byAddress = new Limit(options.requestsPerMinute, MINUTE);
  const byAccount = new Limit(options.passesPerHour, HOUR);
  const badTickets = new Limit(options.badTicketsPerHour, HOUR);
  const steamCalls = new Limit(options.steamCallsPerDay, DAY);
  const unknownGames = new Set();
  let warnedAboutProxy = false;
  let warnedAboutBans = false;

  async function askSteam(game, method, params) {
    // Steam counts calls for each publisher key.
    if (steamCalls.isOver(game.steamKey)) throw new Error('Daily Steam limit reached. See STEAM_CALLS_PER_DAY.');

    const query = new URLSearchParams({ key: game.steamKey, appid: game.appId, ...params });
    let answer;
    let data;
    try {
      answer = await fetch(`${options.steamUrl}/${method}/?${query}`, {
        signal: AbortSignal.timeout(8000),
        redirect: 'error',
      });
      if (answer.ok) data = await answer.json();
    } catch {
      // The real error can hold the web address with your key, so never log it.
      throw new Error(`No answer from Steam for ${method}`);
    }
    if (!answer.ok) throw new Error(`Steam answered ${answer.status} for ${method}`);
    if (!data || typeof data !== 'object') throw new Error(`Strange answer from Steam for ${method}`);
    return data;
  }

  async function ownsGame(game, steamid) {
    const answer = await askSteam(game, 'ISteamUser/CheckAppOwnership/v4', { steamid });
    const owns = (answer.appownership || answer).ownsapp;
    if (typeof owns !== 'boolean') throw new Error('Strange answer from Steam about ownership');
    return owns;
  }

  // Returns the player's Steam ID, or refuses.
  async function checkTicket(game, ticket, address) {
    const answer = await askSteam(game, 'ISteamUserAuth/AuthenticateUserTicket/v1', {
      ticket,
      identity: TICKET_NAME,
    });
    const { params: player, error } = answer.response || {};
    const code = Number(error && error.errorcode);

    // Real players do not send these. Too many and the address must wait.
    if (code === INVALID_TICKET || code === BROKEN_TICKET) badTickets.isOver(address);

    // Only a clear "invalid ticket" is the player's fault. Anything else means try again.
    if (code === INVALID_TICKET) throw new PlayerError(403, { denied: true });
    if (!player || player.result !== 'OK' || !/^\d{1,20}$/.test(player.steamid)) {
      throw new Error(`Steam could not check a ticket, code ${code || 'unknown'}`);
    }

    if (byAccount.isOver(`${game.appId} ${player.steamid}`)) throw new PlayerError(429);

    const noBanInfo = (game.blockGameBan && typeof player.publisherbanned !== 'boolean') ||
      (game.blockVacBan && typeof player.vacbanned !== 'boolean');
    if (noBanInfo && !warnedAboutBans) {
      warnedAboutBans = true;
      console.warn('Steam sent no ban information, so BLOCK_BANNED does not work right now.');
    }
    if ((game.blockGameBan && player.publisherbanned) || (game.blockVacBan && player.vacbanned)) {
      throw new PlayerError(403, { denied: true, banned: true });
    }

    // The owner can be a family member who shares the game.
    if (await ownsGame(game, player.steamid)) return player.steamid;
    const owner = player.ownersteamid;
    if (owner && owner !== '0' && owner !== player.steamid && await ownsGame(game, owner)) return player.steamid;
    throw new PlayerError(403, { denied: true });
  }

  function getAddress(request) {
    let address = cleanAddress(request.socket.remoteAddress);
    if (address === '127.0.0.1' || address === '::1' || address === options.trustedProxy) {
      // The proxy adds the real address last. Earlier ones can be fake.
      const last = cleanAddress(String(request.headers['x-forwarded-for'] || '').split(',').pop().trim());
      if (net.isIP(last)) {
        address = last;
      } else if (!warnedAboutProxy) {
        warnedAboutProxy = true;
        console.warn('Your proxy does not send X-Forwarded-For, so all players share one limit.');
      }
    }
    // One home can use many IPv6 addresses, so count them together.
    return net.isIPv6(address) ? homeNetwork(address) : address;
  }

  async function handle(request, response) {
    if (request.method !== 'POST' || request.url !== '/check') throw new PlayerError(404);
    const address = getAddress(request);
    if (byAddress.isOver(address) || badTickets.isFull(address)) throw new PlayerError(429);

    const question = await readBody(request);
    const isGood = question && typeof question.ticket === 'string' && typeof question.code === 'string' &&
      typeof question.appId === 'string' && /^[1-9]\d{0,9}$/.test(question.appId) &&
      /^([0-9a-f]{2}){1,2560}$/i.test(question.ticket) && /^[0-9a-f]{32}$/.test(question.code) &&
      typeof question.device === 'string' && /^[0-9a-f]{64}$/.test(question.device);
    if (!isGood) throw new PlayerError(400);

    // Never trust the App ID from the player. It must be one of your games.
    const game = options.games.get(question.appId);
    if (!game) {
      if (unknownGames.size < 20 && !unknownGames.has(question.appId)) {
        unknownGames.add(question.appId);
        console.warn(`Refused App ID ${question.appId}. If it is your game, add it to STEAM_APP_IDS.`);
      }
      throw new PlayerError(404);
    }

    // Each ticket works only once.
    const ticket = question.ticket.toLowerCase();
    if (!used.add(ticket)) throw new PlayerError(403, { denied: true });

    let steamId;
    try {
      steamId = await checkTicket(game, ticket, address);
    } catch (error) {
      // If Steam had a problem, the ticket was not really used.
      if (error instanceof PlayerError) used.save(ticket);
      else used.remove(ticket);
      throw error;
    }
    used.save(ticket);

    const pass = [steamId, game.appId, question.code, Math.floor(Date.now() / 1000), question.device].join('|');
    const signature = crypto.sign('sha256', Buffer.from(pass), signKey).toString('base64');
    send(response, 200, { pass, signature });
  }

  // The time limits only work when they are set here.
  const server = http.createServer({
    headersTimeout: 10000,
    requestTimeout: 15000,
    connectionsCheckingInterval: 5000,
  }, (request, response) => {
    handle(request, response).catch((error) => {
      if (response.destroyed || response.headersSent) return;
      if (error instanceof PlayerError) return send(response, error.status, error.data);
      // A Steam or server problem is not the player's fault, so never say "denied" here.
      console.error(error.message);
      send(response, 503, {});
    });
  });
  server.maxConnections = 1000;

  used.clean();
  setInterval(() => used.clean(), HOUR).unref();
  setInterval(() => {
    byAddress.clean();
    byAccount.clean();
    badTickets.clean();
  }, MINUTE).unref();

  server.on('error', (error) => {
    console.error(`Could not start: ${error.code}`);
    process.exit(1);
  });
  server.listen(options.port, options.host, () => {
    console.log(`License server is running on ${options.host} port ${options.port}`);
    console.log(`Games: ${[...options.games.keys()].join(', ')}`);
  });
}

function cleanAddress(address) {
  return String(address || '').replace(/^::ffff:(?=\d+\.)/i, '');
}

// The first half of an IPv6 address.
function homeNetwork(address) {
  const [front, back] = address.split('%')[0].split('::');
  const first = front ? front.split(':') : [];
  if (back !== undefined) {
    const last = back ? back.split(':') : [];
    while (first.length + last.length < 8) first.push('0');
    first.push(...last);
  }
  return first.slice(0, 4).map((part) => parseInt(part, 16).toString(16)).join(':');
}

async function readBody(request) {
  let body = '';
  for await (const part of request) {
    body += part;
    if (body.length > MAX_BODY) return null;
  }
  try {
    return JSON.parse(body);
  } catch {
    return null;
  }
}

function send(response, status, data) {
  response.writeHead(status, { 'Content-Type': 'application/json', 'Connection': 'close' });
  response.end(JSON.stringify(data));
}

try {
  if (Number(process.versions.node.split('.')[0]) < 22) throw new SetupError('Please use Node.js 24.');
  if (process.argv[2] === 'makekey') makeKey();
  else start();
} catch (error) {
  if (!(error instanceof SetupError)) throw error;
  console.error(error.message);
  process.exit(1);
}

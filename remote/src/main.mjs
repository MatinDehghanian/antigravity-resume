import { createServer } from 'node:http';
import { randomBytes, timingSafeEqual } from 'node:crypto';
import { readFile, mkdir, open, rm } from 'node:fs/promises';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { setTimeout as sleep } from 'node:timers/promises';
import { Antigravity } from './antigravity.mjs';
import { Codex } from './codex.mjs';
import { Control } from './control.mjs';
import { Telegram } from './telegram.mjs';
import { atomicText, bridgeFolder, safeKey, State } from './storage.mjs';

try { process.loadEnvFile(); }
catch (error) { if (error.code !== 'ENOENT') throw error; }

const root = fileURLToPath(new URL('../', import.meta.url));
const folder = bridgeFolder();
await mkdir(folder, { recursive: true, mode: 0o700 });
const lockPath = join(folder, 'remote.pid');
async function acquireLock() {
  try { return await open(lockPath, 'wx', 0o600); }
  catch (error) {
    if (error.code !== 'EEXIST') throw error;
    const pid = Number(await readFile(lockPath, 'utf8'));
    if (Number.isSafeInteger(pid) && pid > 0) {
      try { process.kill(pid, 0); }
      catch (probe) {
        if (probe.code !== 'ESRCH') throw probe;
        await rm(lockPath, { force: true });
        return open(lockPath, 'wx', 0o600);
      }
    }
    throw new Error('Remote Control is already running. Open it from the desktop app.');
  }
}
const lock = await acquireLock();
await lock.writeFile(String(process.pid));
await lock.close();
const state = await State.load(folder);
const adapters = {
  antigravity: new Antigravity(folder, state),
  codex: new Codex({
    binary: process.env.CODEX_BIN || 'codex', transport: process.env.CODEX_TRANSPORT || 'auto',
    socket: process.env.CODEX_SOCKET
  })
};
const control = new Control({ state, adapters });
const session = randomBytes(32).toString('base64url');
let stopped = false;
let telegramStatus = '';

async function configureTelegram(token, owner) {
  const client = new Telegram(token, owner);
  const identity = safeKey(client.token + '|' + client.owner);
  await control.run(async () => {
    if (state.value.bot !== identity) {
      Object.assign(state.value, {
        bot: identity, offset: 0, paired: false, outgoing: {},
        deliveries: {}, questions: {}, baseline: {}
      });
    }
    await state.save();
    control.telegram = client;
    telegramStatus = 'Send /start to your bot in a private chat.';
  });
}
if (process.env.TELEGRAM_BOT_TOKEN && process.env.TELEGRAM_OWNER_ID) {
  try { await configureTelegram(process.env.TELEGRAM_BOT_TOKEN, process.env.TELEGRAM_OWNER_ID); }
  catch (error) { telegramStatus = error.message; }
}

const server = createServer(async (req, res) => {
  try {
    const url = new URL(req.url, 'http://127.0.0.1');
    const localOrigin = 'http://127.0.0.1:' + server.address().port;
    res.setHeader('Cache-Control', 'no-store');
    res.setHeader('Referrer-Policy', 'no-referrer');
    res.setHeader('X-Content-Type-Options', 'nosniff');
    res.setHeader('Content-Security-Policy', "default-src 'self'; style-src 'self'; script-src 'self'; img-src 'self' data:; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'");
    if (req.headers.host !== new URL(localOrigin).host) { res.writeHead(403).end(); return; }
    if (url.pathname.startsWith('/api/')) {
      const supplied = Buffer.from(req.headers['x-dashboard-key'] ?? '');
      const wanted = Buffer.from(session);
      if (supplied.length !== wanted.length || !timingSafeEqual(supplied, wanted) ||
          req.method !== 'GET' && req.headers.origin !== localOrigin) {
        respond(res, 403, { error: 'Open Remote Control from the desktop app again.' });
        return;
      }
      if (req.method === 'GET' && url.pathname === '/api/state') {
        respond(res, 200, { ...control.dashboard, telegramStatus });
        return;
      }
      if (req.method !== 'POST') { respond(res, 405, { error: 'Method not allowed.' }); return; }
      const data = await body(req);
      if (url.pathname === '/api/telegram') {
        await configureTelegram(data.token, data.owner);
      } else if (url.pathname === '/api/select') {
        await control.run(() => control.select(data.key, {
          watch: typeof data.watch === 'boolean' ? data.watch : undefined,
          auto: typeof data.auto === 'boolean' ? data.auto : undefined
        }));
      } else if (url.pathname === '/api/agent') {
        await control.run(() => control.activate(data.source, data.key));
      } else {
        respond(res, 404, { error: 'Unknown route.' });
        return;
      }
      respond(res, 200, { ...control.dashboard, telegramStatus });
      return;
    }
    if (req.method !== 'GET') { res.writeHead(405).end(); return; }
    const staticFiles = {
      '/': ['public/index.html', 'text/html; charset=utf-8'],
      '/dashboard.js': ['public/dashboard.js', 'text/javascript; charset=utf-8'],
      '/dashboard.css': ['public/dashboard.css', 'text/css; charset=utf-8'],
      '/bootstrap.css': ['node_modules/bootstrap/dist/css/bootstrap.min.css', 'text/css; charset=utf-8']
    };
    const entry = staticFiles[url.pathname];
    if (!entry) { res.writeHead(404).end(); return; }
    let data;
    try { data = await readFile(join(root, entry[0])); }
    catch (error) {
      if (url.pathname !== '/bootstrap.css' || error.code !== 'ENOENT') throw error;
      data = await readFile(join(root, 'public/bootstrap.min.css'));
    }
    res.writeHead(200, { 'Content-Type': entry[1] }).end(data);
  } catch (error) {
    respond(res, 400, { error: error.message?.slice(0, 250) ?? 'Request failed.' });
  }
});

server.once('error', async () => {
  await rm(lockPath, { force: true });
  console.error('Remote Control could not bind its local dashboard.');
  process.exitCode = 1;
});

server.listen(0, '127.0.0.1', async () => {
  const address = 'http://127.0.0.1:' + server.address().port + '/#' + session;
  await atomicText(join(folder, 'dashboard.url'), address + '\n');
  console.log('Remote Control dashboard:', address);
  void desktopLoop();
  void codexLoop();
  void telegramLoop();
});

function respond(res, status, value) {
  res.writeHead(status, { 'Content-Type': 'application/json; charset=utf-8' }).end(JSON.stringify(value));
}

async function body(req) {
  if (!req.headers['content-type']?.startsWith('application/json')) throw new Error('Use JSON requests.');
  let length = 0;
  const chunks = [];
  for await (const chunk of req) {
    length += chunk.length;
    if (length > 16000) throw new Error('Request exceeded the size limit.');
    chunks.push(chunk);
  }
  return JSON.parse(Buffer.concat(chunks).toString('utf8'));
}

async function desktopLoop() {
  while (!stopped) {
    try {
      await adapters.antigravity.sync(control.selected, control.paired);
      control.updateChats(adapters.antigravity.chats, 'antigravity');
    } catch { }
    await sleep(2000);
  }
}

async function codexLoop() {
  while (!stopped) {
    try {
      if (!adapters.codex.ready) await adapters.codex.connect();
      const chats = await adapters.codex.list();
      control.updateChats(chats, 'codex');
      for (const chat of control.selected.filter(row => row.source === 'codex')) {
        const available = chats.find(row => row.id === chat.id);
        // A shared server can attach to a loaded thread. A dedicated server opens it only on an explicit reply.
        if (available?.loaded) await adapters.codex.attach(chat.id).catch(() => {});
        if (control.paired && adapters.codex.mode === 'history') await syncSavedCodex(chat.id).catch(() => {});
      }
    } catch { adapters.codex.close(); }
    await sleep(adapters.codex.ready ? 6000 : 15000);
  }
}

async function syncSavedCodex(id) {
  const recent = await adapters.codex.history(id);
  const key = 'codex/' + id;
  await control.run(async () => {
    const existing = state.value.baseline[key];
    if (existing) {
      for (const item of recent.filter(item => !existing.messages.includes(item.id)))
        await control.relay(item);
    }
    state.value.baseline[key] = { messages: [...new Set([...(existing?.messages ?? []), ...recent.map(item => item.id)])].slice(-256) };
    await state.save();
  });
}

async function telegramLoop() {
  while (!stopped) {
    const client = control.telegram;
    if (!client) { await sleep(2000); continue; }
    try {
      const deadlineNear = Object.values(state.value.questions).some(question => question.status === 'waiting' &&
        question.deadline && question.deadline - Date.now() <= 30000);
      const updates = await client.getUpdates(state.value.offset, deadlineNear ? 2 : 25);
      if (client !== control.telegram) continue;
      await consumeUpdates(client, updates);
      await control.run(() => control.flush());
      const answerDue = Object.values(state.value.questions).some(question => question.status === 'waiting' &&
        question.deadline && question.deadline <= Date.now() && control.allowAuto(question.source, question.chat));
      if (answerDue && client === control.telegram) {
        await consumeUpdates(client, await client.getUpdates(state.value.offset, 0));
        if (client === control.telegram) await control.run(() => control.timeouts());
      }
      telegramStatus = control.paired ? 'Connected to your private Telegram chat.' : 'Send /start to your bot in a private chat.';
    } catch (error) {
      telegramStatus = error.message;
      await sleep(3000);
    }
  }
}

async function consumeUpdates(client, updates) {
  for (const update of updates) {
    await control.run(async () => {
      if (client !== control.telegram || update.update_id < state.value.offset) return;
      try { await control.receive(update); }
      catch (error) {
        if (client.owns(update)) await client.send(error.message.slice(0, 180)).catch(() => {});
      }
      state.value.offset = update.update_id + 1;
      await state.save();
    });
  }
}

async function stop() {
  if (stopped) return;
  stopped = true;
  adapters.codex.close();
  server.close();
  await Promise.all(['dashboard.url', 'lease.json', 'remote.pid'].map(file => rm(join(folder, file), { force: true })));
  process.exit(0);
}
process.on('SIGINT', stop);
process.on('SIGTERM', stop);

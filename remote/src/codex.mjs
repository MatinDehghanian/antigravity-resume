import { spawn } from 'node:child_process';
import { createInterface } from 'node:readline';
import { EventEmitter } from 'node:events';
import { safeKey } from './storage.mjs';

const isRecommended = label => /\(\s*recommended\s*\)|^(?:recommended|پیشنهادی)\s*[:：]/iu.test(label);
const permissionWords = /\b(?:approve|allow once|always allow|decline|sudo|irreversible|destructive|permission|sandbox|privilege|credential|password|token|payment|purchase|delete|publish|upload|deploy|exploit|bypass)\b|مجوز|دسترسی|رمز عبور|پرداخت|حذف/iu;
const recommendationWords = /\b(?:i (?:would )?(?:recommend|suggest|propose|prefer)|my recommendation|recommended (?:option|approach)|my suggestion)\b|پیشنهاد(?:م| من| می.کنم)|گزینه.?ی پیشنهادی/iu;
const userQuestion = /\b(?:should i|shall i|would you|do you|which (?:option|approach)|what (?:would you|do you)|does that work)\b|آیا|مایل(?:ید| هستید)|می.خواه(?:ی|ید)|کدام/iu;

export function plainQuestion(chat, item, text) {
  const tail = text.trim().slice(-1600);
  if (!/[?؟]$/u.test(tail) || !userQuestion.test(tail.slice(-380)) || permissionWords.test(tail)) return null;
  return {
    id: 'plain:' + item, chat, source: 'codex',
    fields: [{
      id: 'answer', text: tail,
      options: recommendationWords.test(tail) ? [{ label: 'Use the agent’s recommendation', recommended: true }] : []
    }]
  };
}

export function codexQuestion(threadId, requestId, params) {
  if (!Array.isArray(params.questions) || !params.questions.length || params.questions.length > 3) return null;
  const fields = [];
  for (const question of params.questions) {
    const options = (question.options ?? []).filter(option => typeof option.label === 'string').map(option => ({
      label: option.label, recommended: isRecommended(option.label)
    }));
    if (question.isSecret || typeof question.question !== 'string' || typeof question.id !== 'string' ||
        permissionWords.test([question.header, question.question,
          ...(question.options ?? []).flatMap(option => [option.label, option.description])].join(' '))) return null;
    fields.push({ id: question.id, text: question.question, options, allowOther: question.isOther !== false });
  }
  return { id: 'rpc:' + safeKey(JSON.stringify([threadId, requestId, params.itemId])), source: 'codex', chat: threadId, fields };
}

export class Codex extends EventEmitter {
  #process;
  #pending = new Map();
  #requests = new Map();
  #nextId = 0;
  #attached = new Set();
  #turns = new Map();
  #status = new Map();
  #plain = new Map();
  ready = false;
  reason = 'Connecting to the Codex App Server…';

  constructor({ binary = 'codex', transport = 'auto', socket, env = process.env } = {}) {
    super();
    this.binary = binary;
    this.transport = transport;
    this.socket = socket;
    this.env = { ...env };
    delete this.env.TELEGRAM_BOT_TOKEN;
    delete this.env.TELEGRAM_OWNER_ID;
  }

  async connect() {
    if (this.transport !== 'auto') return this.#open(this.transport);
    try { await this.#open('proxy'); }
    catch {
      this.#process?.kill();
      await this.#open('history');
    }
  }

  async #open(mode) {
    this.mode = mode;
    const args = mode !== 'proxy'
      ? ['app-server'] : ['app-server', 'proxy', ...(this.socket ? ['--sock', this.socket] : [])];
    const child = spawn(this.binary, args, { stdio: ['pipe', 'pipe', 'ignore'], windowsHide: true, env: this.env });
    this.#process = child;
    const stop = () => {
      if (this.#process !== child) return;
      this.ready = false;
      this.reason = 'No reachable Codex App Server. See setup instructions.';
      for (const waiter of this.#pending.values()) waiter.reject(new Error(this.reason));
      this.#pending.clear();
      this.#attached.clear();
      for (const [id, request] of this.#requests) this.emit('resolved', { source: 'codex', chat: request.threadId, id });
      this.#requests.clear();
    };
    this.#process.on('error', stop);
    this.#process.on('exit', stop);
    this.#process.stdin.on('error', stop);
    const reader = createInterface({ input: child.stdout });
    reader.on('line', line => {
      if (this.#process !== child) return;
      try { this.#receive(JSON.parse(line)); }
      catch { /* Skip non-protocol output. */ }
    });
    await this.rpc('initialize', {
      clientInfo: { name: 'agent-resume-remote', title: 'Agent Remote Control', version: '3.0.0' },
      capabilities: { experimentalApi: true, requiredHumanApproval: true }
    });
    this.#write({ method: 'initialized' });
    this.ready = true;
    this.reason = mode === 'proxy' ? 'Connected to the shared Codex App Server' : mode === 'history'
      ? 'Saved Codex conversations · live server unavailable' : 'Connected to a dedicated Codex App Server';
  }

  close() { this.#process?.kill(); }

  #write(message) {
    if (!this.#process?.stdin.writable) throw new Error('Codex is offline.');
    this.#process.stdin.write(JSON.stringify(message) + '\n');
  }

  rpc(method, params = {}) {
    const id = ++this.#nextId;
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        this.#pending.delete(id);
        reject(new Error('Codex did not respond.'));
      }, 10000);
      this.#pending.set(id, {
        resolve: value => { clearTimeout(timer); resolve(value); },
        reject: error => { clearTimeout(timer); reject(error); }
      });
      try { this.#write({ id, method, params }); }
      catch (error) {
        this.#pending.get(id).reject(error);
        this.#pending.delete(id);
      }
    });
  }

  #receive(frame) {
    if (!frame.method && frame.id !== undefined) {
      const request = this.#pending.get(frame.id);
      if (!request) return;
      this.#pending.delete(frame.id);
      if (frame.error) request.reject(new Error(frame.error.message ?? 'Codex request failed.'));
      else request.resolve(frame.result);
      return;
    }
    const { method, params = {}, id } = frame;
    const threadId = params.threadId;
    if (method === 'item/tool/requestUserInput' && id !== undefined) {
      for (const [key, request] of this.#requests) {
        if (request.threadId === threadId && request.id === id) return;
      }
      const question = codexQuestion(threadId, id, params);
      if (question) {
        this.#requests.set(question.id, { id, threadId });
        this.emit('question', question);
      } else {
        this.emit('attention', { source: 'codex', chat: threadId, text: 'Codex needs input in its own interface.' });
      }
      return;
    }
    if (id !== undefined) {
      if (threadId) this.emit('attention', { source: 'codex', chat: threadId, text: 'Codex needs approval in its own interface.' });
      return;
    }
    if (method === 'turn/started' && threadId) {
      this.#turns.set(threadId, params.turn?.id);
      const plain = this.#plain.get(threadId);
      if (plain) this.emit('resolved', { source: 'codex', chat: threadId, id: plain });
      this.#plain.delete(threadId);
    }
    if (method === 'turn/completed') this.#turns.delete(threadId);
    if (method === 'thread/status/changed' && threadId) this.#status.set(threadId, params.status?.type);
    if (method === 'serverRequest/resolved') {
      for (const [key, request] of this.#requests) {
        if (request.id !== params.requestId || request.threadId !== threadId) continue;
        this.#requests.delete(key);
        this.emit('resolved', { source: 'codex', chat: threadId, id: key });
      }
    }
    if (method === 'item/completed' && params.item?.type === 'agentMessage' && params.item.text) {
      const text = params.item.text;
      const question = plainQuestion(threadId, params.item.id, text);
      if (question) {
        this.#plain.set(threadId, question.id);
        this.emit('question', question);
      } else {
        this.emit('message', { source: 'codex', chat: threadId, id: params.item.id, text });
      }
    }
  }

  async list() {
    if (!this.ready) return [];
    const [listed, loaded] = await Promise.all([
      this.rpc('thread/list', { limit: 75, archived: false }),
      this.rpc('thread/loaded/list', { limit: 100 })
    ]);
    const threads = new Map(listed.data.map(item => [item.id, item]));
    for (const id of loaded.data.filter(id => !threads.has(id))) {
      const result = await this.rpc('thread/read', { threadId: id }).catch(() => null);
      if (result?.thread) threads.set(id, result.thread);
    }
    return [...threads.values()].map(item => {
      this.#status.set(item.id, item.status?.type);
      return {
        source: 'codex', id: item.id, title: item.name || item.preview || 'Codex conversation',
        active: item.status?.type === 'active', loaded: loaded.data.includes(item.id),
        status: item.status?.type || 'saved'
      };
    });
  }

  async attach(id) {
    if (!this.ready || this.mode === 'history' || this.#attached.has(id)) return;
    await this.rpc('thread/resume', { threadId: id, excludeTurns: true });
    this.#attached.add(id);
  }

  async reply(id, text) {
    if (this.mode === 'history')
      throw new Error('This Codex connection is read-only. Connect the running App Server to reply.');
    const { thread } = await this.rpc('thread/read', { threadId: id });
    let turn = this.#turns.get(id);
    const input = [{ type: 'text', text, text_elements: [] }];
    if (thread.status?.type === 'active' || this.#status.get(id) === 'active') {
      if (!turn) {
        const history = await this.rpc('thread/turns/list', { threadId: id, limit: 1 }).catch(() => null);
        turn = history?.data?.find(item => item.status === 'inProgress')?.id;
      }
      if (!turn) throw new Error('Codex is active. Wait for its current turn or answer in Codex.');
      await this.rpc('turn/steer', { threadId: id, expectedTurnId: turn, input });
      return;
    }
    await this.attach(id);
    await this.rpc('turn/start', { threadId: id, input });
  }

  async answer(question, values) {
    if (question.id.startsWith('plain:')) {
      if (this.#plain.get(question.chat) !== question.id) throw new Error('This Codex question is no longer active.');
      const text = values.answer.recommended
        ? 'Please follow your recommendation and continue. Ask before any destructive action, permission change, or external transmission.'
        : values.answer.text;
      return this.reply(question.chat, text);
    }
    const request = this.#requests.get(question.id);
    if (!request || request.threadId !== question.chat) throw new Error('This Codex question is no longer active.');
    const answers = Object.fromEntries(question.fields.map(field => [field.id, { answers: [values[field.id].text] }]));
    this.#write({ id: request.id, result: { answers } });
    this.#requests.delete(question.id);
  }

  async history(id) {
    const page = await this.rpc('thread/turns/list', { threadId: id, limit: 6, itemsView: 'full' }).catch(() => null);
    const turns = page?.data?.slice().reverse() ?? (await this.rpc('thread/read', { threadId: id, includeTurns: true }))
      .thread.turns.slice(-6);
    return turns.flatMap(turn => turn.items ?? [])
      .filter(item => item.type === 'agentMessage' && item.id && item.text)
      .map(item => ({ id: item.id, source: 'codex', chat: id, text: item.text }));
  }
}

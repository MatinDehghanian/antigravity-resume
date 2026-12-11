import test from 'node:test';
import assert from 'node:assert/strict';
import { EventEmitter } from 'node:events';
import { mkdtemp, rm } from 'node:fs/promises';
import { join } from 'node:path';
import { tmpdir } from 'node:os';
import { Control, RESPONSE_WINDOW, timeoutAnswers } from '../src/control.mjs';
import { Telegram, splitText } from '../src/telegram.mjs';
import { codexQuestion } from '../src/codex.mjs';
import { Antigravity } from '../src/antigravity.mjs';
import { State, atomicJson } from '../src/storage.mjs';

const field = { id: 'answer', text: 'Which architecture?', options: [{ recommended: true, label: 'Use an event queue (Recommended)' }] };
const chat = '11fedb2e-f975-4110-9cb4-9c89d601ebeb';
const key = 'antigravity/' + chat;

function harness() {
  let time = 1_000_000;
  const outbound = [];
  const sentToAgents = [];
  const stored = { paired: true, selection: {}, questions: {}, deliveries: {}, baseline: {}, threads: {}, agent: 'antigravity' };
  const state = { value: stored, save: async () => {} };
  const telegram = {
    owns: update => update.message?.from.id === 123,
    send: async (text, keyboard) => {
      outbound.push({ text, keyboard });
      return { message_id: outbound.length };
    }
  };
  const adapters = Object.fromEntries(['antigravity', 'codex'].map(source => {
    const adapter = new EventEmitter();
    adapter.answer = async (item, answers) => { sentToAgents.push({ source, item, answers }); };
    adapter.reply = async (id, text) => { sentToAgents.push({ source, id, text }); };
    return [source, adapter];
  }));
  const control = new Control({ state, adapters, telegram, now: () => time });
  control.updateChats([{ source: 'antigravity', id: chat, title: 'First chat' }], 'antigravity');
  control.updateChats([{ source: 'codex', id: 'cx-1', title: 'Codex chat' }], 'codex');
  return { control, stored, outbound, sentToAgents, advance: ms => { time += ms; } };
}

test('five minutes starts from Telegram delivery and replies route back to the question owner', async () => {
  const { control, advance, stored, outbound, sentToAgents } = harness();
  await control.select(key, { watch: true, auto: true });
  await control.question({ source: 'antigravity', chat, id: 'q-1', fields: [field] });
  advance(RESPONSE_WINDOW);
  await control.timeouts();
  assert.equal(sentToAgents.length, 0);
  await control.flush();
  assert.match(outbound[0].keyboard[0][0].text, /Recommended/);
  advance(RESPONSE_WINDOW - 1000);
  await control.timeouts();
  assert.equal(sentToAgents.length, 0);
  await control.activate('codex', 'codex/cx-1');
  await control.receive({ message: { from: { id: 123 }, text: 'Please use a bounded queue.', reply_to_message: { message_id: 1 } } });
  advance(1001);
  await control.timeouts();
  assert.equal(sentToAgents.length, 1);
  assert.equal(sentToAgents[0].source, 'antigravity');
  assert.equal(sentToAgents[0].answers.answer.text, 'Please use a bounded queue.');
  assert.equal(Object.values(stored.questions)[0].status, 'answered');
});

test('auto-answer is opt-in and uses only one explicitly recommended option', async () => {
  const { control, advance, sentToAgents } = harness();
  await control.select(key, { watch: true, auto: true });
  await control.question({ source: 'antigravity', chat, id: 'q-2', fields: [field] });
  await control.flush();
  advance(RESPONSE_WINDOW);
  await control.timeouts();
  await control.timeouts();
  assert.equal(sentToAgents.length, 1);
  assert.equal(sentToAgents[0].answers.answer.recommended, true);
  assert.equal(timeoutAnswers({ fields: [{ ...field, options: [] }], answers: {}, status: 'waiting', deadline: 1 }, 2, true), null);
  assert.equal(timeoutAnswers({ fields: [field], answers: {}, status: 'waiting', deadline: 1 }, 2, false), null);
});

test('the bot accepts messages and buttons from the configured private account only', () => {
  const bot = new Telegram('12345:abcdefghijklmnopqrstuvwxyz', '123');
  assert.equal(bot.owns({ message: { chat: { id: 123, type: 'private' }, from: { id: 123 } } }), true);
  assert.equal(bot.owns({ message: { chat: { id: 123, type: 'group' }, from: { id: 123 } } }), false);
  assert.equal(bot.owns({ callback_query: { message: { chat: { id: 123, type: 'private' } }, from: { id: 124 } } }), false);
  assert.equal(splitText('😀'.repeat(2500)).join(''), '😀'.repeat(2500));
});

test('Codex structured questions exclude permission prompts and secret fields', () => {
  const normal = { id: 'choice', question: 'Choose a formatter.', options: [{ label: 'Default (Recommended)' }] };
  assert.equal(codexQuestion('t', 2, { itemId: 'i', questions: [normal] }).fields[0].options[0].recommended, true);
  assert.equal(codexQuestion('t', 2, { itemId: 'i', questions: [{ ...normal, isSecret: true }] }), null);
  assert.equal(codexQuestion('t', 2, { itemId: 'i', questions: [{ ...normal, question: 'Grant permission?' }] }), null);
});

test('Antigravity snapshot relay skips history and exports one shared reset', async () => {
  const folder = await mkdtemp(join(tmpdir(), 'antigravity-remote-'));
  try {
    const state = await State.load(folder);
    const bridge = new Antigravity(folder, state, () => 10_000);
    const observed = [];
    bridge.on('message', item => { observed.push(item.text); });
    const snapshot = {
      connected: true, updated: 9999, reset: 100_000, chats: [{ id: chat, title: 'Chat' }],
      live: { [chat]: { observed: 9999, messages: [{ id: 'one', text: 'old message' }] } }
    };
    await atomicJson(join(folder, 'snapshot.json'), snapshot);
    await bridge.sync([{ source: 'antigravity', id: chat }], true);
    assert.deepEqual(observed, []);
    assert.equal(bridge.reset, 100_000);
    snapshot.live[chat].messages.push({ id: 'two', text: 'new message' });
    await atomicJson(join(folder, 'snapshot.json'), snapshot);
    await bridge.sync([{ source: 'antigravity', id: chat }], true);
    assert.deepEqual(observed, ['new message']);
  } finally { await rm(folder, { recursive: true, force: true }); }
});

import { EventEmitter } from 'node:events';
import { randomUUID } from 'node:crypto';
import { rm } from 'node:fs/promises';
import { join } from 'node:path';
import { setTimeout as sleep } from 'node:timers/promises';
import { atomicJson, readJson } from './storage.mjs';

export class Antigravity extends EventEmitter {
  ready = false;
  reset = null;
  chats = [];

  constructor(folder, state, now = Date.now) {
    super();
    this.folder = folder;
    this.state = state;
    this.now = now;
  }

  async sync(selected, deferAnswers) {
    const now = this.now();
    const watched = selected.filter(chat => chat.source === 'antigravity').map(chat => chat.id);
    await atomicJson(join(this.folder, 'lease.json'), { expires: now + 25000, watched, deferAnswers });
    const snapshot = await readJson(join(this.folder, 'snapshot.json'), {});
    this.ready = snapshot.connected === true && snapshot.updated > now - 22000;
    this.reset = Number.isFinite(snapshot.reset) && snapshot.reset > 0 ? snapshot.reset : null;
    if (!this.ready) return;
    this.chats = (snapshot.chats ?? []).map(chat => ({ ...chat, source: 'antigravity', active: snapshot.live?.[chat.id]?.busy === true }));
    let changed = false;
    for (const id of watched) {
      const observed = snapshot.live?.[id];
      if (!observed || observed.observed < now - 180000) continue;
      const key = 'antigravity/' + id;
      const before = this.state.value.baseline[key];
      const messages = observed.messages ?? [];
      if (!before) {
        this.state.value.baseline[key] = { messages: messages.map(item => item.id), question: null };
        changed = true;
      } else if (!observed.busy) {
        const outgoing = messages.filter(item => !before.messages.includes(item.id));
        for (const item of outgoing) {
          if (!observed.question || item.text.trim() !== observed.question.text.trim())
            await this.emitAsync('message', { source: 'antigravity', chat: id, ...item });
        }
        if (outgoing.length) {
          before.messages = [...new Set([...before.messages, ...outgoing.map(item => item.id)])].slice(-256);
          changed = true;
        }
      }
      const track = this.state.value.baseline[key];
      const question = observed.question;
      if (track.question && track.question !== question?.id) {
        await this.emitAsync('resolved', { source: 'antigravity', chat: id, id: track.question });
        track.question = null;
        changed = true;
      }
      if (question && track.question !== question.id) {
        await this.emitAsync('question', {
          source: 'antigravity', chat: id, id: question.id,
          fields: [{ id: 'answer', text: question.text, options: question.recommendation
            ? [{ label: question.recommendation, recommended: true }] : [] }]
        });
        track.question = question.id;
        changed = true;
      }
    }
    if (changed) await this.state.save();
  }

  async emitAsync(type, item) {
    for (const listener of this.listeners(type)) await listener(item);
  }

  reply(chat, text) { return this.#deliver(chat, 'reply', text); }

  answer(question, values) {
    const answer = values.answer;
    return this.#deliver(question.chat, answer.recommended ? 'recommend' : 'reply', answer.text, question.id);
  }

  async #deliver(chat, kind, text, question = null) {
    if (!this.ready) throw new Error('Antigravity desktop is offline.');
    const id = randomUUID();
    const inbox = join(this.folder, 'inbox', id + '.json');
    const response = join(this.folder, 'outbox', id + '.json');
    const expires = this.now() + 55000;
    await atomicJson(inbox, { id, chat, kind, question, text, expires });
    while (this.now() < expires + 3000) {
      const result = await readJson(response);
      if (result) {
        await rm(response, { force: true });
        if (!result.ok) throw new Error(result.error);
        return;
      }
      await sleep(500);
    }
    await rm(inbox, { force: true });
    throw new Error('Antigravity did not confirm delivery. Check the conversation before retrying.');
  }
}

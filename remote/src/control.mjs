import { safeKey } from './storage.mjs';
import { splitText } from './telegram.mjs';

const providers = ['antigravity', 'codex'];
const keyOf = (source, id) => source + '/' + id;
const nameOf = source => source === 'codex' ? 'Codex' : 'Antigravity';
const button = (text, callback_data) => ({ text: text.slice(0, 68), callback_data });
export const RESPONSE_WINDOW = 5 * 60 * 1000;

export function timeoutAnswers(question, now, autoAnswer) {
  if (!autoAnswer || question.status !== 'waiting' || !question.deadline || now < question.deadline) return null;
  const answers = { ...question.answers };
  for (const field of question.fields) {
    if (answers[field.id]) continue;
    const recommended = field.options.filter(option => option.recommended);
    if (recommended.length !== 1) return null;
    answers[field.id] = { text: recommended[0].label, recommended: true };
  }
  return answers;
}

export class Control {
  chats = new Map();
  #exclusive = Promise.resolve();

  constructor({ state, adapters, telegram, now = Date.now }) {
    this.state = state;
    this.adapters = adapters;
    this.telegram = telegram;
    this.now = now;
    this.data = state.value;
    this.data.outgoing ??= {};
    for (const request of Object.values(this.data.questions)) {
      if (request.status === 'sending') request.status = 'uncertain';
    }
    for (const adapter of Object.values(adapters)) {
      adapter.on('message', item => this.run(() => this.relay(item)));
      adapter.on('attention', item => this.run(() => this.relay({ ...item, id: safeKey(item.text) })));
      adapter.on('question', item => this.run(() => this.question(item)));
      adapter.on('resolved', item => this.run(() => this.resolve(item)));
    }
  }

  run(callback) {
    const next = this.#exclusive.catch(() => {}).then(callback);
    this.#exclusive = next.catch(() => {});
    return next;
  }

  get paired() { return Boolean(this.telegram && this.data.paired); }
  get selected() { return Object.values(this.data.selection).filter(item => item.watch); }

  updateChats(chats, source) {
    for (const [key, chat] of this.chats) if (chat.source === source) this.chats.delete(key);
    for (const chat of chats) this.chats.set(keyOf(chat.source, chat.id), chat);
  }

  get dashboard() {
    const rows = [...new Map([...Object.entries(this.data.selection), ...this.chats]).entries()].map(([key, chat]) => ({
      ...chat, key, watch: this.data.selection[key]?.watch ?? false, auto: this.allowAuto(chat.source, chat.id)
    })).sort((a, b) => Number(b.active) - Number(a.active) || a.title.localeCompare(b.title));
    return {
      chats: rows, agent: this.data.agent, activeChat: this.data.activeChat, paired: this.paired,
      telegramConfigured: !!this.telegram, reset: this.adapters.antigravity.reset,
      providers: Object.fromEntries(providers.map(source => [source, {
        ready: this.adapters[source].ready, reason: this.adapters[source].reason
      }])),
      questions: Object.values(this.data.questions).filter(item => item.status === 'waiting' && this.isShared(item))
        .map(item => ({ source: item.source, chat: item.chat, fields: item.fields, deadline: item.deadline }))
    };
  }

  allowAuto(source, id) {
    const key = keyOf(source, id);
    return this.data.selection[key]?.auto ?? this.chats.get(key)?.autoAnswer ?? false;
  }

  isShared(item) { return this.paired && this.data.selection[keyOf(item.source, item.chat)]?.watch === true; }

  async select(key, changes) {
    const chat = this.chats.get(key) ?? this.data.selection[key];
    if (!chat) throw new Error('Conversation not found.');
    const prior = this.data.selection[key] ?? {};
    const { source, id, title } = chat;
    const watch = changes.watch ?? prior.watch ?? false;
    this.data.selection[key] = { source, id, title, watch, auto: changes.auto ?? prior.auto };
    if (!watch) {
      delete this.data.baseline[key];
      for (const item of Object.values(this.data.questions)) {
        if (keyOf(item.source, item.chat) === key && item.status === 'waiting') item.status = 'closed';
      }
    }
    await this.state.save();
    return this.data.selection[key];
  }

  async activate(agent, key) {
    if (!providers.includes(agent)) throw new Error('Unknown agent.');
    const chat = key ? this.chats.get(key) ?? this.data.selection[key] : null;
    if (key && (!chat || chat.source !== agent)) throw new Error('Conversation not found for this agent.');
    this.data.agent = agent;
    this.data.activeChat = key ?? null;
    await this.state.save();
  }

  label(item) {
    const info = this.chats.get(keyOf(item.source, item.chat)) ?? this.data.selection[keyOf(item.source, item.chat)];
    return '[' + nameOf(item.source) + ' · ' + (info?.title || 'Conversation').slice(0, 100) + ']';
  }

  async relay(item) {
    if (!item.id || !this.isShared(item)) return;
    const key = safeKey(JSON.stringify([item.source, item.chat, item.id]));
    if (this.data.deliveries['sent:' + key] || this.data.outgoing[key]) return;
    const parts = splitText(item.text);
    this.data.outgoing[key] = { item: { source: item.source, chat: item.chat }, parts, next: 0 };
    await this.state.save();
  }

  async question(item) {
    if (!this.isShared(item)) return;
    const key = safeKey(JSON.stringify([item.source, item.chat, item.id]));
    if (this.data.questions[key]) return;
    const record = {
      ...item, key, status: 'waiting', answers: {}, started: this.now(), deadline: null, delivery: {}
    };
    for (const [index, field] of record.fields.entries()) {
      const event = key + '-' + index;
      this.data.outgoing[event] = {
        item: { source: item.source, chat: item.chat }, field: index, question: key, next: 0,
        parts: splitText(field.text)
      };
    }
    this.data.questions[key] = record;
    await this.state.save();
  }

  async resolve(item) {
    const key = safeKey(JSON.stringify([item.source, item.chat, item.id]));
    const record = this.data.questions[key];
    if (record?.status === 'waiting') {
      record.status = 'closed';
      await this.state.save();
    }
  }

  async flush() {
    if (!this.paired) return;
    for (const [key, delivery] of Object.entries(this.data.outgoing).slice(0, 12)) {
      const question = delivery.question ? this.data.questions[delivery.question] : null;
      if (!this.isShared(delivery.item) || question && question.status !== 'waiting') {
        delete this.data.outgoing[key];
        await this.state.save();
        continue;
      }
      for (; delivery.next < delivery.parts.length;) {
        const index = delivery.next;
        const last = index === delivery.parts.length - 1;
        const field = question?.fields[delivery.field];
        const keyboard = last && field ? field.options.slice(0, 10).map((option, choice) =>
          [button((option.recommended ? '★ ' : '') + option.label, 'q:' + question.key + ':' + delivery.field + ':' + choice)]) : undefined;
        const instruction = last && field ? '\n\n' + (field.allowOther === false
          ? 'Choose an option below.' : 'Reply to this message to answer.') : '';
        const response = await this.telegram.send(this.label(delivery.item) + '\n\n' + delivery.parts[index] + instruction, keyboard);
        this.data.deliveries[response.message_id] = { ...delivery.item, question: question?.key, field: delivery.field };
        delivery.next += 1;
        if (last && question) {
          question.delivery[delivery.field] = response.message_id;
          if (Object.keys(question.delivery).length === question.fields.length)
            question.deadline = this.now() + RESPONSE_WINDOW;
        }
        await this.state.save();
      }
      this.data.deliveries['sent:' + key] = this.now();
      delete this.data.outgoing[key];
      await this.state.save();
    }
  }

  async timeouts() {
    for (const item of Object.values(this.data.questions)) {
      if (!this.isShared(item)) continue;
      const answers = timeoutAnswers(item, this.now(), this.allowAuto(item.source, item.chat));
      if (answers) await this.dispatch(item, answers, true);
    }
  }

  async receive(update) {
    if (!this.telegram.owns(update)) return;
    if (update.callback_query) return this.callback(update.callback_query);
    const message = update.message;
    if (!message?.text) return;
    const text = message.text.trim();
    if (text === '/start') {
      this.data.paired = true;
      await this.state.save();
      await this.telegram.send('Remote Control is connected. Enable sharing for a conversation in /chats. Use /agents to switch agents, or reply directly to an agent message.', [
        [button('Antigravity', 's:antigravity'), button('Codex', 's:codex')]
      ]);
      return;
    }
    if (!this.paired) return;
    if (text === '/agents') {
      await this.telegram.send('Select an agent:', [[button('Antigravity', 's:antigravity'), button('Codex', 's:codex')]]);
      return;
    }
    if (text === '/chats') return this.listChats(0);
    if (text === '/status') {
      const reset = this.adapters.antigravity.reset;
      return this.telegram.send(nameOf(this.data.agent) + ' is selected. ' + this.selected.length + ' shared conversation(s).' +
        (reset ? '\nAntigravity quota resets at ' + new Date(reset).toISOString() + ' UTC.' : ''));
    }
    const route = this.data.deliveries[message.reply_to_message?.message_id];
    if (route?.question) return this.addAnswer(route.question, route.field, text);
    const active = this.data.selection[this.data.activeChat];
    const target = route ?? (active && { source: active.source, chat: active.id });
    const payload = text.startsWith('/reply ') ? text.slice(7).trim() : text;
    if (text.startsWith('/') && !text.startsWith('/reply ')) return this.telegram.send('Use /agents, /chats, /status, or /reply <message>.');
    if (!target || !this.isShared(target)) return this.telegram.send('Share and select a conversation in /chats first.');
    this.sendReply(target, payload);
    return this.telegram.send('Sending to ' + this.label(target) + '…');
  }

  async callback(query) {
    if (!this.paired) return this.telegram.answer(query.id, 'Send /start first.');
    const [action, token, field, choice] = String(query.data).split(':');
    if (action === 'q') {
      const result = await this.addAnswer(token, +field, null, +choice);
      return this.telegram.answer(query.id, result ?? 'Answer recorded');
    }
    try {
      if (action === 's') {
        await this.activate(token);
        await this.telegram.answer(query.id, nameOf(token));
        return this.listChats(0);
      }
      if (action === 'p') {
        await this.telegram.answer(query.id, 'Opening conversations');
        return this.listChats(Number(token));
      }
      const row = this.dashboard.chats.find(chat => safeKey(chat.key) === token);
      if (!row) return this.telegram.answer(query.id, 'Conversation is unavailable');
      if (action === 'open') {
        await this.activate(row.source, row.key);
        await this.telegram.answer(query.id, 'Conversation selected');
      } else if (action === 'watch') {
        await this.select(row.key, { watch: !row.watch });
        await this.telegram.answer(query.id, row.watch ? 'Sharing disabled' : 'Sharing enabled');
      } else if (action === 'auto') {
        await this.select(row.key, { auto: !row.auto });
        await this.telegram.answer(query.id, row.auto ? 'Auto-answer disabled' : 'Auto-answer enabled');
      } else return this.telegram.answer(query.id, 'Unknown action');
      return this.chatMenu(row.key);
    } catch (error) {
      return this.telegram.answer(query.id, error.message.slice(0, 120));
    }
  }

  async listChats(page) {
    const rows = this.dashboard.chats.filter(item => item.source === this.data.agent);
    const index = Math.max(0, Math.min(Math.floor((rows.length - 1) / 8), Number.isFinite(page) ? page : 0));
    const keyboard = rows.slice(index * 8, index * 8 + 8).map(chat => [button(
      (chat.active ? '● ' : '') + (chat.watch ? '✓ ' : '') + chat.title, 'open:' + safeKey(chat.key))]);
    const pages = [];
    if (index > 0) pages.push(button('Previous', 'p:' + (index - 1)));
    if ((index + 1) * 8 < rows.length) pages.push(button('Next', 'p:' + (index + 1)));
    if (pages.length) keyboard.push(pages);
    keyboard.push([button('Antigravity', 's:antigravity'), button('Codex', 's:codex')]);
    return this.telegram.send(rows.length ? 'Select a ' + nameOf(this.data.agent) + ' conversation:' :
      'No ' + nameOf(this.data.agent) + ' conversations are available.', keyboard);
  }

  async chatMenu(key) {
    const row = this.dashboard.chats.find(item => item.key === key);
    if (!row) return;
    const token = safeKey(key);
    return this.telegram.send(nameOf(row.source) + ' · ' + row.title.slice(0, 250) + '\n' +
      (row.watch ? 'Shared. Reply here or to an agent message.' : 'Enable sharing to receive and reply to messages.'), [
      [button(row.watch ? 'Stop sharing' : 'Share conversation', 'watch:' + token),
        button(row.auto ? 'Turn auto-answer off' : 'Turn auto-answer on', 'auto:' + token)],
      [button('Back to conversations', 'p:0')]
    ]);
  }

  async addAnswer(key, fieldIndex, text, choice) {
    const item = this.data.questions[key];
    const field = item?.fields[fieldIndex];
    if (!field || item.status !== 'waiting' || !this.isShared(item)) return 'Question is no longer waiting';
    const option = choice !== undefined ? field.options[choice] : null;
    if (choice !== undefined && !option) return 'This option is no longer available';
    if (!option && field.allowOther === false) return 'Choose an option';
    const answer = option?.label ?? text?.trim();
    if (!answer || answer.length > 4000) return 'Answer with up to 4,000 characters';
    item.answers[field.id] = { text: answer, recommended: option?.recommended === true };
    await this.state.save();
    if (item.fields.every(field => item.answers[field.id])) await this.dispatch(item, item.answers, false);
    return undefined;
  }

  async dispatch(item, answers, automatic) {
    if (item.status !== 'waiting') return;
    item.status = 'sending';
    await this.state.save();
    const telegram = this.telegram;
    void this.adapters[item.source].answer(item, answers).then(
      () => this.run(async () => {
        item.status = 'answered';
        await this.state.save();
        if (this.paired && this.telegram === telegram) await telegram.send((automatic ? 'Auto-answer sent to ' : 'Answer sent to ') + this.label(item));
      }),
      error => this.run(async () => {
        item.status = 'uncertain';
        await this.state.save();
        if (this.paired && this.telegram === telegram) await telegram.send(this.label(item) + '\n' + error.message.slice(0, 300));
      })
    ).catch(() => {});
  }

  sendReply(target, text) {
    if (!text || text.length > 4000) throw new Error('Send a text message of up to 4,000 characters.');
    const telegram = this.telegram;
    void this.adapters[target.source].reply(target.chat, text).then(
      () => this.telegram === telegram && telegram.send('Sent to ' + this.label(target)),
      error => this.telegram === telegram && telegram.send(this.label(target) + '\n' + error.message.slice(0, 300))
    ).catch(() => {});
  }
}

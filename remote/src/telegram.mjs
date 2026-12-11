export function splitText(value, capacity = 3600) {
  const parts = [];
  let rest = value;
  while (rest.length > capacity) {
    let split = rest.lastIndexOf('\n', capacity);
    if (split < capacity / 2) split = capacity;
    if (/^[\uDC00-\uDFFF]/u.test(rest.slice(split, split + 1))) split -= 1;
    parts.push(rest.slice(0, split));
    rest = rest.slice(split);
  }
  if (rest) parts.push(rest);
  return parts;
}

export class Telegram {
  constructor(token, owner, fetcher = fetch) {
    if (!/^\d{5,20}:[A-Za-z0-9_-]{20,}$/u.test(token) || !/^[1-9]\d{0,15}$/u.test(String(owner)))
      throw new Error('Enter a BotFather token and a numeric Telegram user ID.');
    this.token = token;
    this.owner = String(owner);
    this.fetcher = fetcher;
  }

  async call(method, params = {}) {
    let response;
    try {
      response = await this.fetcher('https://api.telegram.org/bot' + this.token + '/' + method, {
        method: 'POST', headers: { 'content-type': 'application/json' },
        body: JSON.stringify(params), signal: AbortSignal.timeout(method === 'getUpdates' ? 35000 : 10000)
      });
    } catch { throw new Error('Telegram is temporarily unreachable.'); }
    const value = await response.json().catch(() => null);
    if (!response.ok || !value?.ok) throw new Error('Telegram rejected ' + method + ' (' + response.status + ').');
    return value.result;
  }

  send(text, keyboard) {
    return this.call('sendMessage', {
      chat_id: this.owner, text, protect_content: true,
      link_preview_options: { is_disabled: true },
      ...(keyboard?.length ? { reply_markup: { inline_keyboard: keyboard } } : {})
    });
  }

  answer(id, text) { return this.call('answerCallbackQuery', { callback_query_id: id, text }); }

  getUpdates(offset, timeout = 25) {
    return this.call('getUpdates', { offset, timeout, allowed_updates: ['message', 'callback_query'] });
  }

  owns(update) {
    const message = update.message ?? update.callback_query?.message;
    const sender = update.callback_query?.from ?? message?.from;
    return message?.chat?.type === 'private' && String(message.chat.id) === this.owner &&
      String(sender?.id) === this.owner;
  }
}

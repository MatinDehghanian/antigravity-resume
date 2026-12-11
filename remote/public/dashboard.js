const $ = selector => document.querySelector(selector);
const nav = [...document.querySelectorAll('[data-agent]')];
const session = location.hash.slice(1) || sessionStorage.getItem('dashboard-key');
if (location.hash.length > 1) {
  sessionStorage.setItem('dashboard-key', session);
  history.replaceState(null, '', '/');
}
let state;
let lastRows;
let changing = false;
let refreshed = 0;
const buttonFor = item => nav.find(button => button.dataset.agent === item);
const nameFor = source => source === 'codex' ? 'Codex' : 'Antigravity';

async function request(path, data) {
  const headers = { 'x-dashboard-key': session ?? '' };
  if (data) headers['content-type'] = 'application/json';
  const response = await fetch('/api/' + path, { method: data ? 'POST' : 'GET', headers,
    body: data ? JSON.stringify(data) : undefined, cache: 'no-store' });
  const value = await response.json();
  if (!response.ok) throw new Error(value.error);
  return value;
}

function showError(error) {
  $('#error').classList.toggle('d-none', !error);
  $('#error').textContent = error?.message ?? '';
}

async function act(path, data) {
  if (changing) return;
  changing = true;
  try { state = await request(path, data); showError(null); render(); }
  catch (error) { showError(error); lastRows = null; renderRows(); }
  finally { changing = false; refreshed = Date.now(); }
}

async function refresh() {
  if (changing || Date.now() - refreshed < 1200) return;
  try {
    const snapshot = await request('state');
    if (changing) return;
    state = snapshot;
    showError(null);
    render();
  } catch (error) { showError(error); }
}

function render() {
  for (const [source, status] of Object.entries(state.providers)) {
    buttonFor(source).setAttribute('aria-pressed', String(state.agent === source));
    $('#' + source + '-dot').classList.toggle('online', status.ready);
  }
  $('#telegram-dot').classList.toggle('online', state.paired);
  $('#rail-telegram').textContent = state.paired ? 'Telegram connected' : 'Telegram disconnected';
  $('#setup-toggle').textContent = state.paired ? 'Telegram settings' : 'Set up Telegram';
  $('#telegram-status').textContent = state.telegramStatus ?? '';
  $('#shared').textContent = state.chats.filter(chat => chat.watch).length;
  $('#questions').textContent = state.questions.length;
  $('#conversations').textContent = nameFor(state.agent) + ' conversations';
  const provider = state.providers[state.agent];
  $('#provider-status').textContent = provider.reason ?? (provider.ready
    ? 'Desktop app connected' : 'Open the Antigravity desktop app');
  renderRows();
  renderClock();
}

function renderClock() {
  const reset = state?.reset;
  const seconds = reset ? Math.max(0, Math.ceil((reset - Date.now()) / 1000)) : null;
  $('#reset').textContent = seconds === null ? '—' :
    [Math.floor(seconds / 3600), Math.floor(seconds / 60) % 60, seconds % 60].map(n => String(n).padStart(2, '0')).join(':');
  $('#reset-at').textContent = reset ? new Date(reset).toLocaleString() : 'Waiting for a quota notice';
}

function cell(className) {
  const item = document.createElement('td');
  if (className) item.className = className;
  return item;
}

function renderRows() {
  if (!state) return;
  const filter = $('#filter').value.trim().toLowerCase();
  const rows = state.chats.filter(chat => chat.source === state.agent && chat.title.toLowerCase().includes(filter));
  const signature = JSON.stringify([rows, state.activeChat]);
  if (signature === lastRows) return;
  lastRows = signature;
  const previous = document.activeElement?.dataset.focus;
  $('#chat-rows').replaceChildren(...rows.map(chat => {
    const tr = document.createElement('tr');
    const title = cell('conversation');
    const target = document.createElement('button');
    target.type = 'button';
    target.className = 'btn btn-link';
    target.textContent = chat.title;
    target.dataset.focus = chat.key + '/open';
    target.setAttribute('aria-current', state.activeChat === chat.key ? 'true' : 'false');
    target.addEventListener('click', () => act('agent', { source: chat.source, key: chat.key }));
    title.append(target);
    const status = cell();
    const chip = document.createElement('span');
    chip.className = 'status-chip' + (chat.active ? ' active' : '');
    chip.textContent = state.activeChat === chat.key ? 'Selected' :
      chat.active ? 'Running' : ({ notLoaded: 'Saved', idle: 'Idle', systemError: 'Needs attention' }[chat.status] || chat.status || 'Available');
    status.append(chip);
    tr.append(title, status, switchCell(chat, 'watch', 'Share'), switchCell(chat, 'auto', 'Auto-answer'));
    return tr;
  }));
  $('#empty').classList.toggle('d-none', rows.length > 0);
  $('#empty').textContent = filter ? 'No conversations match your search.' : 'No conversations are available for this agent.';
  if (previous) [...document.querySelectorAll('[data-focus]')].find(item => item.dataset.focus === previous)?.focus();
}

function switchCell(chat, key, label) {
  const td = cell();
  const wrapper = document.createElement('div');
  wrapper.className = 'form-check form-switch';
  const control = document.createElement('input');
  control.className = 'form-check-input';
  control.type = 'checkbox';
  control.setAttribute('role', 'switch');
  control.setAttribute('aria-label', label + ' ' + chat.title);
  control.dataset.focus = chat.key + '/' + key;
  control.checked = chat[key];
  control.disabled = key === 'auto' && !chat.watch;
  control.addEventListener('change', () => act('select', { key: chat.key, [key]: control.checked }));
  wrapper.append(control);
  td.append(wrapper);
  return td;
}

for (const item of nav) item.addEventListener('click', () => act('agent', { source: item.dataset.agent }));
$('#filter').addEventListener('input', renderRows);
$('#setup-toggle').addEventListener('click', () => {
  const panel = $('#telegram-setup');
  panel.classList.toggle('d-none');
  if (!panel.classList.contains('d-none')) panel.querySelector('input').focus();
});
$('#telegram-form').addEventListener('submit', event => {
  event.preventDefault();
  const fields = Object.fromEntries(new FormData(event.currentTarget));
  event.currentTarget.reset();
  void act('telegram', fields);
});
void refresh();
setInterval(refresh, 2000);
setInterval(renderClock, 1000);

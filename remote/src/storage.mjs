import { mkdir, readFile, rename, writeFile } from 'node:fs/promises';
import { randomUUID, createHash } from 'node:crypto';
import { dirname, join } from 'node:path';
import { homedir } from 'node:os';

export function bridgeFolder(env = process.env) {
  const platformFolder = process.platform === 'win32'
    ? join(env.LOCALAPPDATA || join(homedir(), 'AppData', 'Local'), 'AntigravityResume')
    : join(homedir(), 'Library', 'Application Support', 'AntigravityResume');
  return join(env.AGENT_RESUME_HOME || platformFolder, 'bridge');
}

export const safeKey = value => createHash('sha256').update(value).digest('base64url').slice(0, 18);

export async function readJson(path, fallback = null) {
  try { return JSON.parse(await readFile(path, 'utf8')); }
  catch (error) {
    if (error.code === 'ENOENT') return fallback;
    throw error;
  }
}

export async function atomicText(path, text) {
  await mkdir(dirname(path), { recursive: true, mode: 0o700 });
  const temp = path + '.' + randomUUID() + '.tmp';
  await writeFile(temp, text, { encoding: 'utf8', mode: 0o600 });
  await rename(temp, path);
}

export const atomicJson = (path, value) => atomicText(path, JSON.stringify(value));

export class State {
  #pending = Promise.resolve();
  constructor(path, stored) {
    this.path = path;
    this.value = {
      selection: {}, questions: {}, deliveries: {}, baseline: {}, threads: {},
      offset: 0, agent: 'antigravity', activeChat: null, ...stored
    };
  }

  static async load(folder) {
    const path = join(folder, 'remote-state.json');
    return new State(path, await readJson(path, {}));
  }

  save() {
    const data = JSON.stringify(this.value);
    this.#pending = this.#pending.catch(() => {}).then(() => atomicText(this.path, data));
    return this.#pending;
  }
}

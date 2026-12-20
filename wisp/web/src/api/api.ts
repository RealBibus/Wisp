import type {
  AdminTokenDto,
  AdminUserDto,
  AuthResponse,
  BotDto,
  ChatDto,
  ChatListResponse,
  ClientConfigDto,
  CreateBotResponse,
  LimitsDto,
  LinkPreviewDto,
  MessageDto,
  MessageListResponse,
  PollDto,
  ServiceToggleDto,
  Session,
  SessionDto,
  TelegramAuthDto,
  TelegramPollResponse,
  TelegramStartDto,
  UserDto,
  WallpaperDto,
} from '../types';
import { aeadDecrypt, aeadEncrypt } from '../content/ignis/crypto';

// ---- Ignis Cloud: прикладное шифрование REST (XChaCha20-Poly1305) ----

const cloudText = new TextEncoder();
const cloudDecode = new TextDecoder();
const CLOUD_MARKER = 'ign2:';

function cloudAad(method: string, url: string): Uint8Array {
  let pathname = url;
  try {
    pathname = new URL(url, window.location.origin).pathname;
  } catch {
    // оставляем url как есть
  }
  return cloudText.encode(method.toUpperCase() + ' ' + pathname);
}

function cloudToB64(data: Uint8Array): string {
  let binary = '';
  for (let i = 0; i < data.length; i++) binary += String.fromCharCode(data[i]);
  return btoa(binary);
}

function cloudFromB64(value: string): Uint8Array {
  const binary = atob(value);
  const out = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) out[i] = binary.charCodeAt(i);
  return out;
}

function sealCloudText(key: Uint8Array, text: string, method: string, url: string): string {
  const nonce = new Uint8Array(24);
  crypto.getRandomValues(nonce);
  const ciphertext = aeadEncrypt(key, nonce, cloudText.encode(text), cloudAad(method, url));
  const frame = new Uint8Array(24 + ciphertext.length);
  frame.set(nonce, 0);
  frame.set(ciphertext, 24);
  return CLOUD_MARKER + cloudToB64(frame);
}

function openCloudText(key: Uint8Array, text: string, method: string, url: string): string {
  const frame = cloudFromB64(text.slice(CLOUD_MARKER.length).trim());
  if (frame.length < 40) throw new Error('ignis cloud: short frame');
  const plain = aeadDecrypt(key, frame.slice(0, 24), frame.slice(24), cloudAad(method, url));
  return cloudDecode.decode(plain);
}

/** AAD multipart-части: "part:<pathname>" — как на сервере (IgnisCloudParts). */
function partAad(url: string): Uint8Array {
  const pathname = new URL(url, location.origin).pathname;
  return cloudText.encode('part:' + pathname);
}

/** Шифрует файловые части FormData в ign2-конверты; текстовые поля остаются открытыми. */
async function sealFormParts(key: Uint8Array, url: string, form: FormData): Promise<FormData> {
  const sealed = new FormData();
  const aad = partAad(url);
  for (const [name, value] of form.entries()) {
    if (typeof value === 'object' && value instanceof Blob) {
      const plain = new Uint8Array(await value.arrayBuffer());
      const nonce = crypto.getRandomValues(new Uint8Array(24));
      const ciphertext = aeadEncrypt(key, nonce, plain, aad);
      const frame = new Uint8Array(24 + ciphertext.length);
      frame.set(nonce, 0);
      frame.set(ciphertext, 24);
      const envelope = CLOUD_MARKER + cloudToB64(frame);
      sealed.append(name, new Blob([envelope], { type: 'application/octet-stream' }),
        (value as File).name || 'upload.bin');
    } else {
      sealed.append(name, value);
    }
  }
  return sealed;
}

const SESSION_KEY = 'wisp.session';
const SERVERS_KEY = 'wisp.servers';
const SERVED_ORIGIN = /^https?:$/.test(window.location.protocol) && window.location.host
  ? window.location.origin
  : '';
export const DEFAULT_SERVER = SERVED_ORIGIN || 'http://26.68.224.240:8080';
export const SERVER_PRESETS = Array.from(new Set([
  DEFAULT_SERVER,
  'http://26.68.224.240:8080',
  'http://localhost:8080',
]));

export class ApiError extends Error {
  status: number;
  code: string;
  details: unknown;
  requestId?: string;

  constructor(status: number, code: string, message: string, details?: unknown, requestId?: string) {
    super(message);
    this.status = status;
    this.code = code;
    this.details = details;
    this.requestId = requestId;
  }
}

function normalizeServer(value: string): string {
  let url = (value || '').trim();
  if (!url) return DEFAULT_SERVER;
  if (!/^https?:\/\//i.test(url)) url = 'http://' + url;
  return url.replace(/\/+$/, '');
}

export function expiration(session: AuthResponse): number {
  if (session.expiresAt) {
    const parsed = Date.parse(session.expiresAt);
    if (Number.isFinite(parsed)) return parsed;
  }
  const seconds = Number(session.expiresIn) || 900;
  return Date.now() + seconds * 1000;
}

export function loadSession(): Session | null {
  try {
    const raw = localStorage.getItem(SESSION_KEY);
    if (!raw) return null;
    const parsed = JSON.parse(raw) as Session;
    if (!parsed.accessToken || !parsed.refreshToken || !parsed.server) return null;
    return parsed;
  } catch {
    return null;
  }
}

export function saveSession(session: Session | null): void {
  if (session) localStorage.setItem(SESSION_KEY, JSON.stringify(session));
  else localStorage.removeItem(SESSION_KEY);
}

export function loadServers(): string[] {
  try {
    const parsed = JSON.parse(localStorage.getItem(SERVERS_KEY) || '[]');
    if (Array.isArray(parsed)) {
      const list = parsed.filter((x): x is string => typeof x === 'string').map(normalizeServer);
      return Array.from(new Set([DEFAULT_SERVER, ...list]));
    }
  } catch {

  }
  return [DEFAULT_SERVER];
}

export function saveServers(servers: string[]): void {
  const list = Array.from(new Set(servers.map(normalizeServer)));
  localStorage.setItem(SERVERS_KEY, JSON.stringify(list));
}

export class ApiClient {
  server: string;
  session: Session | null;
  onSessionChange?: (session: Session | null) => void;
  private refreshPromise: Promise<Session> | null = null;
  // Ignis Cloud: ключ и sid активной WS-сессии (устанавливаются на noise.ready).
  // Хранятся парой в одной ссылке: ключ и sid всегда согласованы,
  // даже при гонке реконнекта (старый сокет закрывается после нового).
  private cloud: { key: Uint8Array; sid: string } | null = null;

  constructor(server: string, session: Session | null = null) {
    this.server = normalizeServer(server);
    this.session = session;
  }

  get baseUrl(): string {
    return this.server;
  }

  get apiUrl(): string {
    return this.server + '/api/v1';
  }

  setServer(server: string): void {
    this.server = normalizeServer(server);
  }

  /** Включает шифрование REST (Ignis Cloud) для этой сессии Noise-канала. */
  setCloudContext(restKey: Uint8Array, sid: string): void {
    this.cloud = { key: restKey, sid };
  }

  /** Сбрасывает контекст; с привязкой к sid, чтобы чужое закрытие не стёрло активный канал. */
  clearCloudContext(sid?: string): void {
    if (sid === undefined || this.cloud === null || this.cloud.sid === sid) {
      this.cloud = null;
    }
  }

  setSession(session: Session | null): void {
    this.session = session;
    saveSession(session);
    this.onSessionChange?.(session);
  }

  clearSession(): void {
    this.setSession(null);
  }

  async token(): Promise<string> {
    if (!this.session) throw new ApiError(401, 'UNAUTHORIZED', 'Not signed in.');
    if (Date.now() < this.session.expiresAt - 60_000) return this.session.accessToken;
    return (await this.refresh()).accessToken;
  }

  async refresh(): Promise<Session> {
    if (this.refreshPromise) return this.refreshPromise;
    if (!this.session) throw new ApiError(401, 'UNAUTHORIZED', 'Not signed in.');
    const current = this.session;
    this.refreshPromise = (async () => {
      const response = await this.request<AuthResponse>('/auth/refresh', {
        method: 'POST',
        body: JSON.stringify({ refreshToken: current.refreshToken }),
      }, false);
      const next: Session = {
        server: this.server,
        user: response.user,
        accessToken: response.accessToken,
        refreshToken: response.refreshToken,
        expiresAt: expiration(response),
      };
      if (this.session?.refreshToken === current.refreshToken) this.setSession(next);
      return next;
    })();
    try {
      return await this.refreshPromise;
    } finally {
      this.refreshPromise = null;
    }
  }

  private async parse<T>(response: Response, method = 'GET', url = ''): Promise<T> {
    if (response.status === 204) return undefined as T;
    let text = await response.text();
    if (!text) return undefined as T;
    if (text.startsWith(CLOUD_MARKER) && this.cloud) {
      try {
        text = openCloudText(this.cloud.key, text, method, url);
      } catch {
        throw new ApiError(response.status, 'IGNIS_CLOUD', 'Failed to decrypt the server response.');
      }
    }
    let body: any;
    try {
      body = JSON.parse(text);
    } catch {
      if (response.ok) return text as T;
      throw new ApiError(response.status, 'INVALID_RESPONSE', text);
    }
    if (!response.ok) {
      const error = body?.error || body || {};
      throw new ApiError(
        response.status,
        error.code || 'HTTP_' + response.status,
        error.message || `Request failed (${response.status})`,
        error.details,
        error.requestId || response.headers.get('X-Request-ID') || undefined,
      );
    }
    return body as T;
  }

  async request<T>(
    path: string,
    init: RequestInit = {},
    authenticated = true,
    allowRefresh = true,
  ): Promise<T> {
    const url = /^https?:\/\//i.test(path) ? path : this.apiUrl + path;
    const headers = new Headers(init.headers || {});
    if (authenticated) {
      headers.set('Authorization', 'Bearer ' + await this.token());
    }
    let body = init.body;
    const isForm = typeof FormData !== 'undefined' && body instanceof FormData;
    if (body && !isForm && !headers.has('Content-Type')) {
      headers.set('Content-Type', 'application/json');
    }
    // Ignis Cloud: шифруем JSON-тела; multipart-формы помечаем, а содержимое
    // файловых частей шифруем по частям (сервер разворачивает IgnisCloudParts).
    const cloud = this.cloud !== null;
    if (cloud) {
      headers.set('X-Ignis-Cloud', 'v1');
      headers.set('X-Ignis-Session', this.cloud!.sid);
      if (typeof body === 'string') {
        body = sealCloudText(this.cloud!.key, body, init.method || 'GET', url);
        headers.set('Content-Type', 'application/json');
      } else if (isForm) {
        body = await sealFormParts(this.cloud!.key, url, body as FormData);
      }
    }

    const response = await fetch(url, { ...init, body, headers });
    if (response.status === 401 && authenticated && allowRefresh && this.session) {
      try {
        await this.refresh();
        return await this.request<T>(path, init, authenticated, false);
      } catch {

      }
    }
    return this.parse<T>(response, init.method || 'GET', url);
  }

  async adminRequest<T>(path: string, secret: string, init: RequestInit = {}): Promise<T> {
    const headers = new Headers(init.headers || {});
    headers.set('X-Admin-Secret', secret);
    if (init.body && !(typeof FormData !== 'undefined' && init.body instanceof FormData)
        && !headers.has('Content-Type')) {
      headers.set('Content-Type', 'application/json');
    }
    const response = await fetch(this.apiUrl + path, { ...init, headers });
    return this.parse<T>(response);
  }



  async loginWithToken(token: string): Promise<Session> {
    const response = await this.request<AuthResponse>('/auth/token', {
      method: 'POST',
      body: JSON.stringify({ token: token.trim() }),
    }, false);
    return this.applyAuth(response);
  }

  async loginWithTelegram(data: TelegramAuthDto): Promise<Session> {
    const response = await this.request<AuthResponse>('/auth/telegram', {
      method: 'POST',
      body: JSON.stringify(data),
    }, false);
    return this.applyAuth(response);
  }

  async telegramStart(): Promise<TelegramStartDto> {
    return this.request('/auth/telegram/start', {}, false);
  }

  async telegramPoll(state: string): Promise<TelegramPollResponse> {
    return this.request('/auth/telegram/poll?state=' + encodeURIComponent(state), {}, false);
  }

  async githubStart(): Promise<{ authorizeUrl: string; state: string; expiresAt: string }> {
    return this.request('/auth/github/start', {}, false);
  }

  async githubPoll(state: string): Promise<{ status: string; auth?: AuthResponse }> {
    return this.request('/auth/github/poll?state=' + encodeURIComponent(state), {}, false);
  }

  async logout(): Promise<void> {
    const refreshToken = this.session?.refreshToken;
    if (refreshToken) {
      try {
        await this.request('/auth/logout', {
          method: 'POST',
          body: JSON.stringify({ refreshToken }),
        }, false);
      } catch {

      }
    }
    this.clearSession();
  }

  completeGithub(response: AuthResponse): Session {
    return this.applyAuth(response);
  }

  completeTelegram(response: AuthResponse): Session {
    return this.applyAuth(response);
  }

  private applyAuth(response: AuthResponse): Session {
    const session: Session = {
      server: this.server,
      user: response.user,
      accessToken: response.accessToken,
      refreshToken: response.refreshToken,
      expiresAt: expiration(response),
    };
    this.setSession(session);
    return session;
  }

  wsUrl(token?: string): string {
    const url = new URL(this.apiUrl + '/ws');
    url.protocol = url.protocol === 'https:' ? 'wss:' : 'ws:';
    url.searchParams.set('token', token || this.session?.accessToken || '');
    return url.toString();
  }


  /** Заголовки Ignis Cloud для прямых fetch-запросов за медиа (mediaCache). */
  cloudMediaHeaders(): Record<string, string> {
    if (!this.cloud) return {};
    return { 'X-Ignis-Cloud': 'v1', 'X-Ignis-Session': this.cloud.sid };
  }

  /** Расшифровывает ign2-ответ за медиа; не-конверт возвращается как есть. */
  openCloudMedia(method: string, url: string, text: string): string {
    if (!text.startsWith(CLOUD_MARKER) || !this.cloud) return text;
    return openCloudText(this.cloud.key, text, method, url);
  }

  mediaUrl(value?: string | null): string {    if (!value) return '';
    let url = value.trim();

    if (/^(blob|data):/i.test(url)) return url;
    if (url.startsWith('//')) url = 'https:' + url;
    if (/^https?:\/\//i.test(url)) {
      const parsed = new URL(url);



      if (parsed.pathname.startsWith('/media/')) {
        const base = new URL(this.server);
        parsed.protocol = base.protocol;
        parsed.host = base.host;
      }
      return parsed.toString();
    }
    return this.server + (url.startsWith('/') ? url : '/' + url);
  }



  me(): Promise<{ user: UserDto }> {
    return this.request('/users/me');
  }

  updateProfile(body: { nickname?: string; username?: string; bio?: string; birthDate?: string | null; showBirthDate?: boolean }): Promise<{ user: UserDto }> {
    return this.request('/users/me', { method: 'PATCH', body: JSON.stringify(body) });
  }

  sessions(): Promise<{ items: SessionDto[] }> {
    return this.request('/sessions');
  }

  deleteSession(id: string): Promise<void> {
    return this.request('/sessions/' + encodeURIComponent(id), { method: 'DELETE' });
  }

  revokeOtherSessions(): Promise<void> {
    return this.request('/sessions/others', { method: 'DELETE' });
  }

  bots(): Promise<{ items: BotDto[] }> {
    return this.request('/bots');
  }

  createBot(name: string, description?: string, settings?: { greeting?: string; capabilities?: string }): Promise<CreateBotResponse> {
    return this.request('/bots', {
      method: 'POST',
      body: JSON.stringify({ name, ...(description ? { description } : {}), ...settings }),
    });
  }

  deleteBot(id: string): Promise<void> {
    return this.request('/bots/' + encodeURIComponent(id), { method: 'DELETE' });
  }

  updateBot(id: string, body: { name?: string; description?: string; greeting?: string; capabilities?: string }): Promise<BotDto> {
    return this.request('/bots/' + encodeURIComponent(id), { method: 'PATCH', body: JSON.stringify(body) });
  }

  botCallback(botUserId: string, messageId: string, callbackData: string): Promise<MessageDto> {
    return this.request('/bots/callback/' + encodeURIComponent(botUserId), {
      method: 'POST',
      body: JSON.stringify({ messageId, callbackData }),
    });
  }

  wallpapers(): Promise<{ items: WallpaperDto[] }> {
    return this.request('/wallpapers');
  }

  publishWallpaper(body: { title: string; settingsJson: string; thumbnailData: string }): Promise<WallpaperDto> {
    return this.request('/wallpapers', { method: 'POST', body: JSON.stringify(body) });
  }

  downloadWallpaper(id: string): Promise<{ fileName: string; thumbnailData: string }> {
    return this.request('/wallpapers/' + encodeURIComponent(id) + '/download', { method: 'POST' });
  }

  updateAvatar(file: File): Promise<{ user: UserDto }> {
    const form = new FormData();
    form.append('avatar', file, file.name);
    return this.request('/users/me/avatar', { method: 'POST', body: form });
  }

  updateBanner(file: File): Promise<{ user: UserDto }> {
    const form = new FormData();
    form.append('banner', file, file.name);
    return this.request('/users/me/banner', { method: 'POST', body: form });
  }

  deleteBanner(): Promise<{ user: UserDto }> {
    return this.request('/users/me/banner', { method: 'DELETE' });
  }


  setStatus(status: string, durationMinutes?: number | null): Promise<void> {
    return this.request('/presence/status', {
      method: 'POST',
      body: JSON.stringify({ status, durationMinutes: durationMinutes ?? null }),
    });
  }

  deleteAvatar(): Promise<{ user: UserDto }> {
    return this.request('/users/me/avatar', { method: 'DELETE' });
  }

  searchUsers(query: string): Promise<{ users: UserDto[] }> {
    return this.request('/users/search?q=' + encodeURIComponent(query));
  }

  usernameAvailable(username: string): Promise<{
    username: string; available: boolean; reason: string | null;
  }> {
    return this.request('/users/username-available?username=' + encodeURIComponent(username), {}, false);
  }

  chats(limit = 30): Promise<ChatListResponse> {
    return this.request('/chats?limit=' + limit);
  }

  createChat(username: string, secret = false): Promise<ChatDto> {
    return this.request('/chats', { method: 'POST', body: JSON.stringify({ username, secret }) });
  }

  messages(chatId: string, limit = 100): Promise<MessageListResponse> {
    return this.request(`/chats/${chatId}/messages?limit=${limit}`);
  }

  pins(chatId: string): Promise<MessageListResponse> {
    return this.request(`/chats/${chatId}/pins`);
  }



  getVoiceTranscript(messageId: string): Promise<{ text: string; source: string }> {
    return this.request(`/messages/${messageId}/transcript`);
  }


  recognizeVoice(messageId: string, wav: Blob): Promise<{ text: string; confidence: number; source: string; engine?: boolean }> {
    const form = new FormData();
    form.append('audio', wav, 'voice.wav');
    return this.request(`/messages/${messageId}/transcript/recognize`, {
      method: 'POST',
      body: form,
    });
  }

  sendText(chatId: string, text: string, replyToId?: string,
           forwardedFrom?: string, forwardedPreview?: string): Promise<MessageDto> {
    return this.request(`/chats/${chatId}/messages`, {
      method: 'POST',
      body: JSON.stringify({
        text,
        ...(replyToId ? { replyToId } : {}),
        ...(forwardedFrom ? { forwardedFrom } : {}),
        ...(forwardedPreview ? { forwardedPreview } : {}),
      }),
    });
  }

  sendIgnisMessage(
    chatId: string, text: string, kind: 'text' | 'ignis', replyToId?: string,
    forwardedFrom?: string, forwardedPreview?: string): Promise<MessageDto> {
    return this.request(`/chats/${chatId}/messages`, {
      method: 'POST',
      body: JSON.stringify({
        text,
        algorithm: 'ignis-v1',
        kind,
        ...(replyToId ? { replyToId } : {}),
        ...(forwardedFrom ? { forwardedFrom } : {}),
        ...(forwardedPreview ? { forwardedPreview } : {}),
      }),
    });
  }

  getIgnisIdentity(userId: string): Promise<{ userId: string; x25519: string; xwing: string }> {
    return this.request(`/ignis/identity/${encodeURIComponent(userId)}`);
  }

  putIgnisIdentity(x25519: string, xwing: string): Promise<{ userId: string; x25519: string; xwing: string }> {
    return this.request('/ignis/identity', {
      method: 'PUT',
      body: JSON.stringify({ x25519, xwing }),
    });
  }

  noiseServer(): Promise<{ x25519Pub: string; xwingPub: string }> {
    return this.request('/noise/server');
  }

  editMessage(chatId: string, messageId: string, text: string): Promise<MessageDto> {
    return this.request(`/chats/${chatId}/messages/${messageId}`, {
      method: 'PATCH',
      body: JSON.stringify({ text }),
    });
  }

  deleteMessage(chatId: string, messageId: string, forEveryone: boolean): Promise<void> {
    return this.request(`/chats/${chatId}/messages/${messageId}`, {
      method: 'DELETE',
      body: JSON.stringify({ forEveryone }),
    });
  }

  forwardMessage(chatId: string, fromChatId: string, messageId: string): Promise<MessageDto> {
    return this.request(`/chats/${chatId}/messages/forward`, {
      method: 'POST',
      body: JSON.stringify({ fromChatId, messageId }),
    });
  }

  pinMessage(chatId: string, messageId: string, scope: 'me' | 'chat', pinned: boolean): Promise<void> {
    return this.request(`/chats/${chatId}/messages/${messageId}/pin`, {
      method: pinned ? 'POST' : 'DELETE',
      body: JSON.stringify({ scope }),
    });
  }

  sendTyping(chatId: string, stopped = false): Promise<void> {
    return this.request(`/chats/${chatId}/typing`, {
      method: 'POST',
      body: JSON.stringify({ stopped }),
    });
  }

  setChatPinned(chatId: string, pinned: boolean): Promise<void> {
    return this.request(`/chats/${chatId}/pin`, { method: pinned ? 'POST' : 'DELETE' });
  }

  setChatMuted(chatId: string, muted: boolean, minutes?: number | null): Promise<void> {
    if (!muted) return this.request(`/chats/${chatId}/mute`, { method: 'DELETE' });
    return this.request(`/chats/${chatId}/mute`, {
      method: 'POST',
      body: JSON.stringify(minutes ? { minutes } : {}),
    });
  }

  deleteChat(chatId: string): Promise<void> {
    return this.request(`/chats/${chatId}`, { method: 'DELETE' });
  }

  markRead(chatId: string): Promise<void> {
    return this.request(`/chats/${chatId}/read`, { method: 'POST' });
  }

  sendVoice(chatId: string, blob: Blob, durationSec: number, replyToId?: string): Promise<MessageDto> {
    const form = new FormData();
    form.append('audio', blob, 'voice.webm');
    form.append('durationSec', String(Math.max(0, Math.round(durationSec))));
    if (replyToId) form.append('replyToId', replyToId);
    return this.request(`/chats/${chatId}/messages/voice`, { method: 'POST', body: form });
  }

  sendMedia(
    chatId: string,
    file: File,
    kind: string,
    replyToId?: string,
    onProgress?: (value: number) => void,
  ): Promise<MessageDto> {
    const form = new FormData();
    form.append('file', file, file.name);
    form.append('kind', kind);
    if (replyToId) form.append('replyToId', replyToId);
    if (!onProgress) {
      return this.request(`/chats/${chatId}/messages/media`, { method: 'POST', body: form });
    }
    const upload = (token: string): Promise<MessageDto> => new Promise((resolve, reject) => {
      const xhr = new XMLHttpRequest();
      xhr.open('POST', `${this.apiUrl}/chats/${chatId}/messages/media`);
      xhr.setRequestHeader('Authorization', `Bearer ${token}`);
      xhr.upload.onprogress = (event) => {
        if (event.lengthComputable) onProgress(event.total > 0 ? event.loaded / event.total : 0);
      };
      xhr.onerror = () => reject(new ApiError(0, 'NETWORK_ERROR', 'Upload failed.'));
      xhr.onload = async () => {
        const response = new Response(xhr.responseText, {
          status: xhr.status,
          headers: { 'Content-Type': xhr.getResponseHeader('Content-Type') || 'application/json' },
        });
        if (xhr.status === 401) {
          try {
            resolve(await this.refresh().then((next) => upload(next.accessToken)));
            return;
          } catch (error) {
            reject(error);
            return;
          }
        }
        try { resolve(await this.parse<MessageDto>(response)); }
        catch (error) { reject(error); }
      };
      xhr.send(form);
    });
    return this.token().then(upload);
  }



  createPoll(chatId: string, question: string, options: string[]): Promise<PollDto> {
    return this.request(`/chats/${chatId}/polls`, {
      method: 'POST',
      body: JSON.stringify({ question, options }),
    });
  }

  votePoll(chatId: string, pollId: string, optionId: string): Promise<PollDto> {
    return this.request(`/chats/${chatId}/polls/${pollId}/vote`, {
      method: 'POST',
      body: JSON.stringify({ optionId }),
    });
  }

  withdrawPollVote(chatId: string, pollId: string): Promise<PollDto> {
    return this.request(`/chats/${chatId}/polls/${pollId}/vote`, { method: 'DELETE' });
  }

  closePoll(chatId: string, pollId: string): Promise<PollDto> {
    return this.request(`/chats/${chatId}/polls/${pollId}/close`, { method: 'POST' });
  }

  config(): Promise<ClientConfigDto> {
    return this.request('/client-config');
  }


  linkPreview(url: string): Promise<LinkPreviewDto> {
    return this.request('/link-preview?url=' + encodeURIComponent(url));
  }

  rtcConfig(): Promise<{ iceServers: RTCIceServer[] }> {
    return this.request('/rtc/config');
  }

  heartbeat(): Promise<void> {
    return this.request('/presence/heartbeat', { method: 'POST' });
  }

  adminTokens(secret: string): Promise<{ items: AdminTokenDto[] }> {
    return this.adminRequest('/admin/tokens', secret);
  }

  issueAdminToken(secret: string, label: string): Promise<{ token: AdminTokenDto; value: string }> {
    return this.adminRequest('/admin/tokens', secret, {
      method: 'POST',
      body: JSON.stringify({ label }),
    });
  }

  revokeAdminToken(secret: string, id: string): Promise<void> {
    return this.adminRequest('/admin/tokens/' + encodeURIComponent(id), secret, { method: 'DELETE' });
  }

  adminLogs(secret: string, lines: number): Promise<{ lines: string[] }> {
    return this.adminRequest(`/admin/logs?lines=${lines}`, secret);
  }

  updateLimits(secret: string, limits: Partial<LimitsDto>): Promise<LimitsDto> {
    return this.adminRequest('/admin/limits', secret, {
      method: 'POST',
      body: JSON.stringify(limits),
    });
  }

  adminServices(secret: string): Promise<{ items: ServiceToggleDto[] }> {
    return this.adminRequest('/admin/services', secret);
  }

  updateServiceToggle(secret: string, service: string, enabled: boolean): Promise<ServiceToggleDto> {
    return this.adminRequest('/admin/services/' + encodeURIComponent(service), secret, {
      method: 'PUT',
      body: JSON.stringify({ enabled }),
    });
  }

  adminUser(secret: string, id: string): Promise<AdminUserDto> {
    return this.adminRequest('/admin/users/' + encodeURIComponent(id) + '/admin', secret);
  }

  setUserAdmin(secret: string, id: string, admin: boolean): Promise<AdminUserDto> {
    return this.adminRequest('/admin/users/' + encodeURIComponent(id) + '/admin', secret, {
      method: 'PUT',
      body: JSON.stringify({ admin }),
    });
  }
}

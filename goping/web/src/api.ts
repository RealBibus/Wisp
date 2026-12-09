import type {
  AdminTokenDto,
  AuthResponse,
  ChatDto,
  ChatListResponse,
  ClientConfigDto,
  LimitsDto,
  LinkPreviewDto,
  MessageDto,
  MessageListResponse,
  PollDto,
  Session,
  UserDto,
} from './types';

const SESSION_KEY = 'goping.session';
const SERVERS_KEY = 'goping.servers';
export const DEFAULT_SERVER = 'http://26.68.224.240:8080';
export const SERVER_PRESETS = [DEFAULT_SERVER, 'http://localhost:8080'];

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
    // ignore malformed local storage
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

  private async parse<T>(response: Response): Promise<T> {
    if (response.status === 204) return undefined as T;
    const text = await response.text();
    if (!text) return undefined as T;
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
    const isForm = typeof FormData !== 'undefined' && init.body instanceof FormData;
    if (init.body && !isForm && !headers.has('Content-Type')) {
      headers.set('Content-Type', 'application/json');
    }

    const response = await fetch(url, { ...init, headers });
    if (response.status === 401 && authenticated && allowRefresh && this.session) {
      try {
        await this.refresh();
        return await this.request<T>(path, init, authenticated, false);
      } catch {
        // fall through to the original error
      }
    }
    return this.parse<T>(response);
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

  // ---------- auth ----------

  async loginWithToken(token: string): Promise<Session> {
    const response = await this.request<AuthResponse>('/auth/token', {
      method: 'POST',
      body: JSON.stringify({ token: token.trim() }),
    }, false);
    return this.applyAuth(response);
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
        // local logout still succeeds if the server is unreachable
      }
    }
    this.clearSession();
  }

  completeGithub(response: AuthResponse): Session {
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

  /** Resolves /media/... against the selected server, including absolute PUBLIC_BASE_URL values. */
  mediaUrl(value?: string | null): string {
    if (!value) return '';
    let url = value.trim();
    // Local previews created with URL.createObjectURL must stay as-is.
    if (/^(blob|data):/i.test(url)) return url;
    if (url.startsWith('//')) url = 'https:' + url;
    if (/^https?:\/\//i.test(url)) {
      const parsed = new URL(url);
      // The server may return an absolute URL built from PUBLIC_BASE_URL. When
      // the web client points at another server, fetch the media from that
      // server instead of the configured public address.
      if (parsed.pathname.startsWith('/media/')) {
        const base = new URL(this.server);
        parsed.protocol = base.protocol;
        parsed.host = base.host;
      }
      return parsed.toString();
    }
    return this.server + (url.startsWith('/') ? url : '/' + url);
  }

  // ---------- users and chats ----------

  me(): Promise<{ user: UserDto }> {
    return this.request('/users/me');
  }

  updateProfile(body: { nickname?: string; username?: string; bio?: string }): Promise<{ user: UserDto }> {
    return this.request('/users/me', { method: 'PATCH', body: JSON.stringify(body) });
  }

  updateAvatar(file: File): Promise<{ user: UserDto }> {
    const form = new FormData();
    form.append('avatar', file, file.name);
    return this.request('/users/me/avatar', { method: 'POST', body: form });
  }

  /** Manual presence status (online / idle / dnd / invisible); minutes null = until changed. */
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

  createChat(username: string): Promise<ChatDto> {
    return this.request('/chats', { method: 'POST', body: JSON.stringify({ username }) });
  }

  messages(chatId: string, limit = 100): Promise<MessageListResponse> {
    return this.request(`/chats/${chatId}/messages?limit=${limit}`);
  }

  pins(chatId: string): Promise<MessageListResponse> {
    return this.request(`/chats/${chatId}/pins`);
  }

  // ---------- расшифровка голосовых (Vosk на сервере) ----------

  getVoiceTranscript(messageId: string): Promise<{ text: string; source: string }> {
    return this.request(`/messages/${messageId}/transcript`);
  }

  /** Расшифровка серверным движком (Vosk ru+en): WAV 16 кГц моно в multipart. */
  recognizeVoice(messageId: string, wav: Blob): Promise<{ text: string; confidence: number; source: string; engine?: boolean }> {
    const form = new FormData();
    form.append('audio', wav, 'voice.wav');
    return this.request(`/messages/${messageId}/transcript/recognize`, {
      method: 'POST',
      body: form,
    });
  }

  sendText(chatId: string, text: string, replyToId?: string): Promise<MessageDto> {
    return this.request(`/chats/${chatId}/messages`, {
      method: 'POST',
      body: JSON.stringify({ text, ...(replyToId ? { replyToId } : {}) }),
    });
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

  // ---------- polls, config and calls ----------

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

  /** Open Graph metadata for a message link (server-side fetch avoids browser CORS). */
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
}

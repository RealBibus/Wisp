/**
 * Клиентская часть Ignis для веба: identity, публикация бандла, хендшейки
 * и Double Ratchet для direct-чатов. Сервер видит только конверты.
 * Состояние хранится в localStorage (незашифрованном, как и сессия входа).
 */
import {
  x25519GeneratePrivateKey,
  x25519PublicKeyFromPrivate,
  xwingGenerate,
  xwingImport,
  hkdfDeriveKey,
} from './crypto';
import { IgnisHandshake } from './handshake';
import { DoubleRatchet } from './ratchet';

export const IGNIS_ALGORITHM = 'ignis-v1';
const STAGE_HANDSHAKE_1 = 0x01;
const STAGE_HANDSHAKE_2 = 0x02;
const STAGE_HANDSHAKE_3 = 0x03;

const IDENTITY_KEY = 'wisp.ignis.identity';
const SESSIONS_KEY = 'wisp.ignis.sessions';

const textEncoder = new TextEncoder();
const textDecoder = new TextDecoder();

export interface IgnisBundle {
  userId: string;
  x25519: string;
  xwing: string;
}

/** Минимальный интерфейс API, нужный сервису. */
export interface IgnisApi {
  getIgnisIdentity(userId: string): Promise<IgnisBundle>;
  putIgnisIdentity(x25519: string, xwing: string): Promise<unknown>;
  sendIgnisMessage(chatId: string, text: string, kind: string): Promise<{ id: string }>;
}

export interface IgnisChatInfo {
  id: string;
  kind: string;
  peerUserId?: string | null;
}

export interface IgnisMessageLike {
  id: string;
  sender: { id: string };
  text: string;
  algorithm?: string;
  kind?: string;
}

interface PeerSession {
  state: 'idle' | 'initiator' | 'responder' | 'active';
  handshake: IgnisHandshake | null;
  ratchet: DoubleRatchet | null;
  pendingOutgoing: string[];
  insistInitiator: boolean;
}

interface SessionBlob {
  peerId: string;
  state: PeerSession['state'];
  insistInitiator: boolean;
  handshakeState: string | null;
  ratchetState: string | null;
  pendingOutgoing: string[];
}

interface StoreBlob {
  sessions: SessionBlob[];
  cache: Record<string, Record<string, string>>;
}

function toBase64(data: Uint8Array): string {
  let binary = '';
  for (let i = 0; i < data.length; i += 0x8000) {
    binary += String.fromCharCode(...data.subarray(i, i + 0x8000));
  }
  return btoa(binary);
}

function fromBase64(value: string): Uint8Array {
  const binary = atob(value);
  const out = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) out[i] = binary.charCodeAt(i);
  return out;
}

function pack(stage: number, payload: Uint8Array): string {
  const out = new Uint8Array(1 + payload.length);
  out[0] = stage;
  out.set(payload, 1);
  return toBase64(out);
}

export class IgnisService {
  private api: IgnisApi | null = null;
  private selfId: string | null = null;
  private x25519Private: Uint8Array | null = null;
  private xwing: ReturnType<typeof xwingGenerate> | null = null;
  private readonly sessions = new Map<string, PeerSession>();
  private cache: Record<string, Record<string, string>> = {};

  isEnabled(chat: IgnisChatInfo): boolean {
    return chat.kind === 'secret' && !!chat.peerUserId;
  }

  async initialize(api: IgnisApi, selfId: string): Promise<void> {
    this.api = api;
    this.selfId = selfId;
    this.loadState();
    if (!this.x25519Private || !this.xwing) {
      this.x25519Private = x25519GeneratePrivateKey();
      this.xwing = xwingGenerate();
      this.saveState();
    }
    try {
      await api.putIgnisIdentity(
        toBase64(x25519PublicKeyFromPrivate(this.x25519Private)),
        toBase64(this.xwing.publicKey),
      );
    } catch {
      // опубликуем при следующем запуске, если сервер недоступен
    }
  }

  // ---- отправка ----

  /** Возвращает сообщение для отправки, либо null, если отправка отложена до хендшейка. */
  async prepareSend(chat: IgnisChatInfo, plaintext: string): Promise<{ text: string; algorithm: string; kind: string } | null> {
    if (!this.isEnabled(chat)) return { text: plaintext, algorithm: 'plain', kind: 'text' };
    const peerId = chat.peerUserId!;
    const session = this.getSession(peerId);

    if (session.state === 'active' && session.ratchet) {
      const envelope = session.ratchet.encrypt(textEncoder.encode(plaintext));
      this.saveState();
      return { text: toBase64(envelope), algorithm: IGNIS_ALGORITHM, kind: 'text' };
    }

    if (session.state === 'initiator' || session.state === 'responder') {
      session.pendingOutgoing.push(plaintext);
      this.saveState();
      return null;
    }

    let peerX25519: Uint8Array;
    let peerXwing: Uint8Array;
    try {
      const bundle = await this.api!.getIgnisIdentity(peerId);
      peerX25519 = fromBase64(bundle.x25519);
      peerXwing = fromBase64(bundle.xwing);
    } catch {
      // У peer'а нет бандла (старый клиент) — отправляем открыто.
      return { text: plaintext, algorithm: 'plain', kind: 'text' };
    }

    try {
      const hs = IgnisHandshake.createInitiator(this.x25519Private!, peerX25519, this.xwing!, peerXwing);
      const m1 = hs.writeMessage1(new Uint8Array(0));
      session.handshake = hs;
      session.state = 'initiator';
      session.insistInitiator = (this.selfId ?? '') < peerId;
      session.pendingOutgoing.push(plaintext);
      this.saveState();
      await this.api!.sendIgnisMessage(chat.id, pack(STAGE_HANDSHAKE_1, m1), 'ignis');
      return null;
    } catch {
      session.state = 'idle';
      return { text: plaintext, algorithm: 'plain', kind: 'text' };
    }
  }

  /** Шифрование готовой сессией (для редактирования). null — сессия не готова. */
  encryptDirect(chat: IgnisChatInfo, plaintext: string): string | null {
    if (!this.isEnabled(chat)) return plaintext;
    const session = this.getSession(chat.peerUserId!);
    if (session.state !== 'active' || !session.ratchet) return null;
    const envelope = session.ratchet.encrypt(textEncoder.encode(plaintext));
    this.saveState();
    return toBase64(envelope);
  }

  // ---- E2E сигналинг звонков (по peerId, любой direct-чат) ----

  hasActiveSession(peerId: string | null | undefined): boolean {
    if (!peerId) return false;
    const session = this.sessions.get(peerId);
    return session?.state === 'active' && !!session.ratchet;
  }

  /** Шифрует текст (сигналинг звонка) ratchet-сессией с peer'ом; null — сессии нет. */
  encryptForPeer(peerId: string, plaintext: string): string | null {
    const session = this.sessions.get(peerId);
    if (session?.state !== 'active' || !session.ratchet) return null;
    const envelope = session.ratchet.encrypt(textEncoder.encode(plaintext));
    this.saveState();
    return toBase64(envelope);
  }

  /** Расшифровывает ratchet-конверт от peer'а; null — нет сессии или повреждено. */
  decryptForPeer(peerId: string, envelopeBase64: string): string | null {
    const session = this.sessions.get(peerId);
    if (session?.state !== 'active' || !session.ratchet) return null;
    let envelope: Uint8Array;
    try { envelope = fromBase64(envelopeBase64); } catch { return null; }
    try {
      return textDecoder.decode(session.ratchet.decrypt(envelope));
    } catch {
      return null;
    }
  }

  // ---- приём ----

  async processIncoming(chatId: string, peerId: string | null | undefined, items: IgnisMessageLike[], allowHandshake = true): Promise<IgnisMessageLike[]> {
    const result: IgnisMessageLike[] = [];
    const deferred: IgnisMessageLike[] = [];
    let changed = false;

    for (const message of items) {
      const isIgnis = message.algorithm === IGNIS_ALGORITHM;
      if (!isIgnis) { result.push(message); continue; }

      if (message.kind === 'ignis') {
        if (allowHandshake) {
          changed = true;
          await this.handleHandshake(chatId, peerId ?? null, message);
        }
        continue;
      }

      if (message.sender.id === this.selfId) {
        const cached = this.cacheGet(chatId, message.id);
        result.push(cached === undefined ? this.unreadable(message) : { ...message, text: cached });
        continue;
      }

      const known = this.cacheGet(chatId, message.id);
      if (known !== undefined) { result.push({ ...message, text: known }); continue; }

      if (peerId && this.tryDecrypt(chatId, peerId, message)) {
        result.push({ ...message, text: this.cacheGet(chatId, message.id)! });
        continue;
      }

      deferred.push(message);
    }

    for (const message of deferred) {
      if (peerId && this.tryDecrypt(chatId, peerId, message)) {
        result.push({ ...message, text: this.cacheGet(chatId, message.id)! });
      } else {
        result.push(this.unreadable(message));
      }
    }

    if (changed) this.saveState();
    return result;
  }

  tryPreview(chat: IgnisChatInfo | null | undefined, message: IgnisMessageLike): string | null {
    if (!chat || !this.isEnabled(chat)) return message.text;
    if (message.algorithm !== IGNIS_ALGORITHM) return message.text;
    if (message.kind === 'ignis') return null;
    const cached = this.cacheGet(chat.id, message.id);
    if (cached !== undefined) return cached;
    if (chat.peerUserId && this.tryDecrypt(chat.id, chat.peerUserId, message)) {
      return this.cacheGet(chat.id, message.id)!;
    }
    return null;
  }

  rememberSent(chatId: string, messageId: string, plaintext: string): void {
    this.cachePut(chatId, messageId, plaintext);
    this.saveState();
  }

  private unreadable(message: IgnisMessageLike): IgnisMessageLike {
    return { ...message, text: 'Unable to decrypt this message.' };
  }

  // ---- хендшейк ----

  private async handleHandshake(chatId: string, peerId: string | null, message: IgnisMessageLike): Promise<void> {
    if (!peerId || !this.x25519Private || !this.xwing) return;
    let raw: Uint8Array;
    try { raw = fromBase64(message.text); } catch { return; }
    if (raw.length < 2) return;
    const stage = raw[0];
    const payload = raw.slice(1);
    const session = this.getSession(peerId);

    try {
      switch (stage) {
        case STAGE_HANDSHAKE_1: {
          if (session.state === 'initiator' && session.insistInitiator) return;
          const hs = IgnisHandshake.createResponder(this.x25519Private, this.xwing);
          hs.readMessage1(payload);
          const m2 = hs.writeMessage2(new Uint8Array(0));
          session.handshake = hs;
          session.state = 'responder';
          session.insistInitiator = (this.selfId ?? '') < peerId;
          this.saveState();
          await this.api!.sendIgnisMessage(chatId, pack(STAGE_HANDSHAKE_2, m2), 'ignis');
          return;
        }
        case STAGE_HANDSHAKE_2: {
          if (session.state !== 'initiator' || !session.handshake) return;
          session.handshake.readMessage2(payload);
          const ratchetPriv = x25519GeneratePrivateKey();
          const ratchetPub = x25519PublicKeyFromPrivate(ratchetPriv);
          const m3 = session.handshake.writeMessage3(ratchetPub);
          const rootKey = hkdfDeriveKey(session.handshake.handshakeHash, 32, new Uint8Array(0), textEncoder.encode('IgnisRoot'));
          const remoteStatic = session.handshake.remoteStaticKey;
          session.ratchet = DoubleRatchet.initSender(rootKey, ratchetPriv, remoteStatic);
          session.state = 'active';
          session.handshake = null;
          this.saveState();
          await this.api!.sendIgnisMessage(chatId, pack(STAGE_HANDSHAKE_3, m3), 'ignis');
          await this.flushPending(chatId, session);
          return;
        }
        case STAGE_HANDSHAKE_3: {
          if (session.state !== 'responder' || !session.handshake) return;
          if (payload.length !== 32) return;
          session.handshake.readMessage3(payload);
          const rootKey = hkdfDeriveKey(session.handshake.handshakeHash, 32, new Uint8Array(0), textEncoder.encode('IgnisRoot'));
          session.ratchet = DoubleRatchet.initResponder(rootKey, this.x25519Private, payload);
          session.state = 'active';
          session.handshake = null;
          this.saveState();
          await this.flushPending(chatId, session);
          return;
        }
      }
    } catch {
      // повреждённый хендшейк не роняет обработку истории
    }
  }

  private async flushPending(chatId: string, session: PeerSession): Promise<void> {
    if (!session.ratchet || session.pendingOutgoing.length === 0) return;
    const queue = [...session.pendingOutgoing];
    session.pendingOutgoing = [];
    for (const plaintext of queue) {
      const envelope = session.ratchet.encrypt(textEncoder.encode(plaintext));
      try {
        const sent = await this.api!.sendIgnisMessage(chatId, toBase64(envelope), 'text');
        if (this.selfId) this.cachePut(chatId, sent.id, plaintext);
      } catch {
        session.pendingOutgoing.push(plaintext);
        break;
      }
    }
    this.saveState();
  }

  // ---- ratchet ----

  private tryDecrypt(chatId: string, peerId: string, message: IgnisMessageLike): boolean {
    const session = this.getSession(peerId);
    if (!session.ratchet) return false;
    let envelope: Uint8Array;
    try { envelope = fromBase64(message.text); } catch { return false; }
    try {
      const data = session.ratchet.decrypt(envelope);
      this.cachePut(chatId, message.id, textDecoder.decode(data));
      this.saveState();
      return true;
    } catch {
      return false;
    }
  }

  // ---- хранилище ----

  private getSession(peerId: string): PeerSession {
    let session = this.sessions.get(peerId);
    if (!session) {
      session = { state: 'idle', handshake: null, ratchet: null, pendingOutgoing: [], insistInitiator: false };
      this.sessions.set(peerId, session);
    }
    return session;
  }

  private cacheGet(chatId: string, messageId: string): string | undefined {
    return this.cache[chatId]?.[messageId];
  }

  private cachePut(chatId: string, messageId: string, plaintext: string): void {
    if (!this.cache[chatId]) this.cache[chatId] = {};
    this.cache[chatId][messageId] = plaintext;
    const byId = this.cache[chatId];
    const ids = Object.keys(byId);
    if (ids.length > 400) {
      for (const id of ids.slice(0, ids.length - 400)) delete byId[id];
    }
    const chatIds = Object.keys(this.cache);
    if (chatIds.length > 50) {
      for (const id of chatIds.slice(0, chatIds.length - 50)) delete this.cache[id];
    }
  }

  private loadState(): void {
    try {
      const identityRaw = localStorage.getItem(IDENTITY_KEY);
      if (identityRaw) {
        const identity = JSON.parse(identityRaw) as { x25519Private: string; xwingPrivate: string };
        this.x25519Private = fromBase64(identity.x25519Private);
        this.xwing = xwingImport(fromBase64(identity.xwingPrivate));
      }
      const sessionsRaw = localStorage.getItem(SESSIONS_KEY);
      if (sessionsRaw) {
        const blob = JSON.parse(sessionsRaw) as StoreBlob;
        this.cache = blob.cache ?? {};
        for (const s of blob.sessions ?? []) {
          const session: PeerSession = {
            state: s.state,
            handshake: null,
            ratchet: null,
            pendingOutgoing: [...(s.pendingOutgoing ?? [])],
            insistInitiator: s.insistInitiator,
          };
          if (this.x25519Private && this.xwing && s.handshakeState) {
            try {
              session.handshake = IgnisHandshake.importPendingState(this.x25519Private, this.xwing, fromBase64(s.handshakeState));
            } catch { /* пропускаем */ }
          }
          if (s.ratchetState) {
            try { session.ratchet = DoubleRatchet.importState(fromBase64(s.ratchetState)); } catch { /* пропускаем */ }
          }
          if (session.state === 'active' && !session.ratchet) session.state = 'idle';
          this.sessions.set(s.peerId, session);
        }
      }
    } catch {
      this.x25519Private = null;
      this.xwing = null;
      this.sessions.clear();
      this.cache = {};
    }
  }

  private saveState(): void {
    try {
      if (this.x25519Private && this.xwing) {
        localStorage.setItem(IDENTITY_KEY, JSON.stringify({
          x25519Private: toBase64(this.x25519Private),
          xwingPrivate: toBase64(this.xwing.decapsulationKey),
        }));
      }
      const sessions: SessionBlob[] = [];
      for (const [peerId, session] of this.sessions) {
        if (session.state === 'idle') continue;
        sessions.push({
          peerId,
          state: session.state,
          insistInitiator: session.insistInitiator,
          handshakeState: session.handshake ? toBase64(session.handshake.exportPendingState()) : null,
          ratchetState: session.ratchet ? toBase64(session.ratchet.exportState()) : null,
          pendingOutgoing: [...session.pendingOutgoing],
        });
      }
      localStorage.setItem(SESSIONS_KEY, JSON.stringify({ sessions, cache: this.cache } satisfies StoreBlob));
    } catch {
      // localStorage может быть переполнен — игнорируем
    }
  }
}

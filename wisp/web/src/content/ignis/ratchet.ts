/**
 * Double Ratchet (Signal spec) — порт Wisp.Ignis.DoubleRatchet.
 * Envelope: header (32-байт ratchet-ключ отправителя + PN u32le + N u64le) || ciphertext.
 * Заголовок аутентифицируется как AEAD associated data.
 */
import {
  aeadDecrypt,
  aeadEncrypt,
  hkdfDeriveKey,
  hmacSha256,
  ratchetNonce,
  x25519GeneratePrivateKey,
  x25519PublicKeyFromPrivate,
  x25519SharedSecret,
} from './crypto';

export const HEADER_SIZE = 32 + 4 + 8;
const MAX_SKIP = 512;

const textEncoder = new TextEncoder();
const textDecoder = new TextDecoder();

function hex(data: Uint8Array): string {
  return Array.from(data, (b) => b.toString(16).padStart(2, '0')).join('');
}

/** KDF_RK: новый root key + chain key из DH-выхода. */
function kdfRoot(rootKey: Uint8Array, dhOut: Uint8Array): [Uint8Array, Uint8Array] {
  const okm = hkdfDeriveKey(dhOut, 64, rootKey, textEncoder.encode('IgnisRatchet'));
  return [okm.slice(0, 32), okm.slice(32, 64)];
}

/** KDF_CK: message key + продвинутый chain key (HMAC-SHA256, как в Signal). */
function kdfChain(chainKey: Uint8Array): [Uint8Array, Uint8Array] {
  const messageKey = hmacSha256(chainKey, new Uint8Array([0x01]));
  const nextChain = hmacSha256(chainKey, new Uint8Array([0x02]));
  return [messageKey, nextChain];
}

function buildHeader(dhPublic: Uint8Array, prevCount: number, count: bigint): Uint8Array {
  const header = new Uint8Array(HEADER_SIZE);
  header.set(dhPublic, 0);
  const view = new DataView(header.buffer);
  view.setUint32(32, prevCount, true);
  view.setBigUint64(36, count, true);
  return header;
}

function parseHeader(header: Uint8Array): { dh: Uint8Array; pn: number; n: bigint } {
  const view = new DataView(header.buffer, header.byteOffset, header.byteLength);
  return {
    dh: header.slice(0, 32),
    pn: view.getUint32(32, true),
    n: view.getBigUint64(36, true),
  };
}

export class DoubleRatchet {
  private rootKey: Uint8Array;
  private chainKeySend: Uint8Array | null;
  private chainKeyRecv: Uint8Array | null;
  private dhPrivate: Uint8Array;
  private dhPublic: Uint8Array;
  private dhRemote: Uint8Array | null;
  private sendCount = 0n;
  private recvCount = 0n;
  private prevSendCount = 0;
  private readonly skipped = new Map<string, Uint8Array>();

  private constructor(rootKey: Uint8Array, dhPrivate: Uint8Array, dhPublic: Uint8Array, dhRemote: Uint8Array | null) {
    this.rootKey = rootKey;
    this.dhPrivate = dhPrivate;
    this.dhPublic = dhPublic;
    this.dhRemote = dhRemote;
    this.chainKeySend = null;
    this.chainKeyRecv = null;
  }

  /** Сессия инициатора: отправная цепочка выводится сразу. */
  static initSender(rootKey: Uint8Array, dhPrivate: Uint8Array, remoteDhPublic: Uint8Array): DoubleRatchet {
    const ratchet = new DoubleRatchet(rootKey, dhPrivate, x25519PublicKeyFromPrivate(dhPrivate), remoteDhPublic);
    const [rk, chain] = kdfRoot(ratchet.rootKey, x25519SharedSecret(dhPrivate, remoteDhPublic));
    ratchet.rootKey = rk;
    ratchet.chainKeySend = chain;
    return ratchet;
  }

  /** Сессия отвечающего: первый полученный заголовок запускает DH ratchet. */
  static initReceiver(rootKey: Uint8Array, dhPrivate: Uint8Array): DoubleRatchet {
    return new DoubleRatchet(rootKey, dhPrivate, x25519PublicKeyFromPrivate(dhPrivate), null);
  }

  /** Отвечающий уже знает ratchet-ключ инициатора (из msg3): обе цепочки готовы сразу. */
  static initResponder(rootKey: Uint8Array, dhPrivate: Uint8Array, remoteDhPublic: Uint8Array): DoubleRatchet {
    const ratchet = new DoubleRatchet(rootKey, dhPrivate, x25519PublicKeyFromPrivate(dhPrivate), null);
    ratchet.dhratchetStep(remoteDhPublic);
    return ratchet;
  }

  encrypt(plaintext: Uint8Array): Uint8Array {
    if (!this.chainKeySend) throw new Error('Ignis: sending chain is not ready yet');
    const [messageKey, nextChain] = kdfChain(this.chainKeySend);
    this.chainKeySend = nextChain;
    const header = buildHeader(this.dhPublic, this.prevSendCount, this.sendCount);
    const ciphertext = aeadEncrypt(messageKey, ratchetNonce(this.sendCount), plaintext, header);
    this.sendCount += 1n;
    const out = new Uint8Array(header.length + ciphertext.length);
    out.set(header, 0);
    out.set(ciphertext, header.length);
    return out;
  }

  decrypt(envelope: Uint8Array): Uint8Array {
    if (envelope.length < HEADER_SIZE + 16) throw new Error('Ignis: envelope too short');
    const header = envelope.slice(0, HEADER_SIZE);
    const ciphertext = envelope.slice(HEADER_SIZE);
    const { dh: headerDh, pn: headerPn, n: headerN } = parseHeader(header);

    if (this.dhRemote && hex(headerDh) === hex(this.dhRemote) && headerN > this.recvCount) {
      const skippedKey = this.takeSkipped(headerDh, headerN);
      if (!skippedKey) this.skipMessages(headerN);
    } else if (!this.dhRemote || hex(headerDh) !== hex(this.dhRemote)) {
      this.skipPreviousChain(headerPn);
      this.dhratchetStep(headerDh);
    }

    if (!this.chainKeyRecv) throw new Error('Ignis: receiving chain is not ready');

    let messageKey = this.takeSkipped(headerDh, headerN);
    if (!messageKey) {
      if (headerN < this.recvCount) throw new Error('Ignis: message replayed');
      this.skipMessages(headerN);
      const [mk, nextChain] = kdfChain(this.chainKeyRecv);
      messageKey = mk;
      this.chainKeyRecv = nextChain;
      this.recvCount += 1n;
    }

    return aeadDecrypt(messageKey, ratchetNonce(headerN), ciphertext, header);
  }

  private skipMessages(until: bigint): void {
    if (!this.chainKeyRecv || !this.dhRemote) return;
    if (this.recvCount + BigInt(MAX_SKIP) < until) throw new Error('Ignis: too many skipped messages');
    while (this.recvCount < until) {
      const [messageKey, nextChain] = kdfChain(this.chainKeyRecv);
      this.chainKeyRecv = nextChain;
      this.skipped.set(hex(this.dhRemote) + ':' + this.recvCount, messageKey);
      this.recvCount += 1n;
    }
  }

  private skipPreviousChain(until: number): void {
    if (!this.chainKeyRecv || !this.dhRemote) return;
    if (this.recvCount + BigInt(MAX_SKIP) < BigInt(until)) throw new Error('Ignis: too many skipped messages');
    while (this.recvCount < BigInt(until)) {
      const [messageKey, nextChain] = kdfChain(this.chainKeyRecv);
      this.chainKeyRecv = nextChain;
      this.skipped.set(hex(this.dhRemote) + ':' + this.recvCount, messageKey);
      this.recvCount += 1n;
    }
  }

  private dhratchetStep(remoteDhPublic: Uint8Array): void {
    this.prevSendCount = Number(this.sendCount);
    this.sendCount = 0n;
    this.recvCount = 0n;
    this.dhRemote = remoteDhPublic;
    const [rkRecv, chainRecv] = kdfRoot(this.rootKey, x25519SharedSecret(this.dhPrivate, remoteDhPublic));
    this.rootKey = rkRecv;
    this.chainKeyRecv = chainRecv;
    this.dhPrivate = x25519GeneratePrivateKey();
    this.dhPublic = x25519PublicKeyFromPrivate(this.dhPrivate);
    const [rkSend, chainSend] = kdfRoot(this.rootKey, x25519SharedSecret(this.dhPrivate, remoteDhPublic));
    this.rootKey = rkSend;
    this.chainKeySend = chainSend;
  }

  private takeSkipped(dh: Uint8Array, n: bigint): Uint8Array | null {
    const key = hex(dh) + ':' + n;
    const messageKey = this.skipped.get(key);
    if (!messageKey) return null;
    this.skipped.delete(key);
    return messageKey;
  }

  // ---- состояние ----

  exportState(): Uint8Array {
    const chunks: Uint8Array[] = [];
    const flag = (present: boolean): Uint8Array => new Uint8Array([present ? 1 : 0]);
    const counters = new Uint8Array(20);
    const view = new DataView(counters.buffer);
    view.setBigUint64(0, this.sendCount, true);
    view.setBigUint64(8, this.recvCount, true);
    view.setUint32(16, this.prevSendCount, true);
    const skippedEntries: Uint8Array[] = [];
    for (const [key, messageKey] of this.skipped) {
      const sep = key.indexOf(':');
      const dh = new Uint8Array(32);
      for (let i = 0; i < 32; i++) dh[i] = parseInt(key.slice(i * 2, i * 2 + 2), 16);
      const n = BigInt(key.slice(sep + 1));
      const entry = new Uint8Array(32 + 8 + 32);
      entry.set(dh, 0);
      new DataView(entry.buffer).setBigUint64(32, n, true);
      entry.set(messageKey, 40);
      skippedEntries.push(entry);
    }
    const count = new Uint8Array(4);
    new DataView(count.buffer).setUint32(0, skippedEntries.length, true);
    chunks.push(
      new Uint8Array([1]),
      this.rootKey,
      flag(!!this.chainKeySend), this.chainKeySend ?? new Uint8Array(0),
      flag(!!this.chainKeyRecv), this.chainKeyRecv ?? new Uint8Array(0),
      this.dhPrivate, this.dhPublic,
      flag(!!this.dhRemote), this.dhRemote ?? new Uint8Array(0),
      counters, count,
      ...skippedEntries,
    );
    const total = chunks.reduce((n2, c) => n2 + c.length, 0);
    const out = new Uint8Array(total);
    let o = 0;
    for (const c of chunks) { out.set(c, o); o += c.length; }
    return out;
  }

  static importState(blob: Uint8Array): DoubleRatchet {
    const view = new DataView(blob.buffer, blob.byteOffset, blob.byteLength);
    let o = 0;
    const byte = (): number => blob[o++];
    const bytes = (n: number): Uint8Array => { const r = blob.slice(o, o + n); o += n; return r; };
    if (byte() !== 1) throw new Error('Ignis: unsupported ratchet state version');
    const ratchet = new DoubleRatchet(bytes(32), bytes(32), bytes(32), null);
    if (byte() === 1) ratchet.chainKeySend = bytes(32);
    if (byte() === 1) ratchet.chainKeyRecv = bytes(32);
    if (byte() === 1) ratchet.dhRemote = bytes(32);
    ratchet.sendCount = view.getBigUint64(o, true); o += 8;
    ratchet.recvCount = view.getBigUint64(o, true); o += 8;
    ratchet.prevSendCount = view.getUint32(o, true); o += 4;
    const skippedCount = view.getUint32(o, true); o += 4;
    for (let i = 0; i < skippedCount; i++) {
      const dh = bytes(32);
      const n = view.getBigUint64(o, true); o += 8;
      const messageKey = bytes(32);
      ratchet.skipped.set(hex(dh) + ':' + n, messageKey);
    }
    return ratchet;
  }
}

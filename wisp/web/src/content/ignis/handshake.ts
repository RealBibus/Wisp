/**
 * Noise XX (X25519) + XWing-статика в msg3 — порт Wisp.Ignis.IgnisHandshake.
 * Побайтово совместим с десктоп-клиентом.
 */
import {
  aeadDecrypt,
  aeadEncrypt,
  hkdfDeriveKey,
  hkdfDeriveTwo,
  x25519GeneratePrivateKey,
  x25519PublicKeyFromPrivate,
  x25519SharedSecret,
  xwingDecapsulate,
  xwingEncapsulate,
  type XWingKeyPair,
} from './crypto';
import { sha256 } from '@noble/hashes/sha2.js';

export const IGNIS_PROTOCOL_NAME = 'Ignis-v1';
export const TAG_SIZE = 16;

function concat(...parts: Uint8Array[]): Uint8Array {
  const out = new Uint8Array(parts.reduce((n, p) => n + p.length, 0));
  let o = 0;
  for (const p of parts) { out.set(p, o); o += p.length; }
  return out;
}

export class IgnisHandshake {
  readonly initiator: boolean;
  private readonly staticPrivate: Uint8Array;
  private readonly staticPublic: Uint8Array;
  private readonly pqStatic: XWingKeyPair;
  private pqRemoteStatic: Uint8Array | null;

  private h: Uint8Array;
  private ck: Uint8Array;
  private cipherKey: Uint8Array | null = null;
  private cipherNonce = 0n;
  private ephemeralPrivate: Uint8Array | null = null;
  private remoteEphemeral: Uint8Array | null = null;
  private remoteStatic: Uint8Array | null = null;

  private constructor(initiator: boolean, staticPrivate: Uint8Array, pqStatic: XWingKeyPair, pqRemoteStatic: Uint8Array | null) {
    this.initiator = initiator;
    this.staticPrivate = staticPrivate;
    this.staticPublic = x25519PublicKeyFromPrivate(staticPrivate);
    this.pqStatic = pqStatic;
    this.pqRemoteStatic = pqRemoteStatic;
    // Noise: h = имя протокола (нуллями до 32 байт), ck = h.
    this.h = new Uint8Array(32);
    this.h.set(new TextEncoder().encode(IGNIS_PROTOCOL_NAME).slice(0, 32));
    this.ck = this.h.slice();
  }

  static createInitiator(staticPrivate: Uint8Array, remoteStaticPublic: Uint8Array, pqStatic: XWingKeyPair, peerPqStaticPublicKey: Uint8Array): IgnisHandshake {
    const hs = new IgnisHandshake(true, staticPrivate, pqStatic, peerPqStaticPublicKey);
    hs.remoteStatic = remoteStaticPublic;
    return hs;
  }

  static createResponder(staticPrivate: Uint8Array, pqStatic: XWingKeyPair): IgnisHandshake {
    return new IgnisHandshake(false, staticPrivate, pqStatic, null);
  }

  /** Responder с заранее заданной эфемеркой (для детерминированных тестов). */
  static createResponderWithEphemeral(staticPrivate: Uint8Array, pqStatic: XWingKeyPair, ephemeralPrivate: Uint8Array): IgnisHandshake {
    const hs = new IgnisHandshake(false, staticPrivate, pqStatic, null);
    hs.ephemeralPrivate = ephemeralPrivate.slice();
    return hs;
  }

  get remoteStaticKey(): Uint8Array {
    if (!this.remoteStatic) throw new Error('Ignis: remote static key is not known yet');
    return this.remoteStatic.slice();
  }

  get handshakeHash(): Uint8Array {
    return this.h.slice();
  }

  private mixHash(data: Uint8Array): void {
    this.h = sha256(concat(this.h, data));
  }

  private mixKey(ikm: Uint8Array): void {
    const [ck, tempK] = hkdfDeriveTwo(this.ck, ikm);
    this.ck = ck;
    this.cipherKey = tempK;
    this.cipherNonce = 0n;
  }

  private encrypt(plaintext: Uint8Array): Uint8Array {
    if (!this.cipherKey) return plaintext.slice(); // keyless: только MixHash
    const nonce = new Uint8Array(24);
    new DataView(nonce.buffer).setBigUint64(16, this.cipherNonce, true);
    const result = aeadEncrypt(this.cipherKey, nonce, plaintext, this.h);
    this.cipherNonce += 1n;
    return result;
  }

  private decrypt(ciphertext: Uint8Array): Uint8Array {
    if (!this.cipherKey) return ciphertext.slice();
    const nonce = new Uint8Array(24);
    new DataView(nonce.buffer).setBigUint64(16, this.cipherNonce, true);
    const result = aeadDecrypt(this.cipherKey, nonce, ciphertext, this.h);
    this.cipherNonce += 1n;
    return result;
  }

  // ---- message 1: -> e ----
  writeMessage1(payload: Uint8Array): Uint8Array {
    if (!this.initiator) throw new Error('Ignis: only the initiator writes message 1');
    this.ephemeralPrivate ??= x25519GeneratePrivateKey();
    const ePublic = x25519PublicKeyFromPrivate(this.ephemeralPrivate);
    this.mixHash(ePublic);
    const body = this.encrypt(payload);
    this.mixHash(body);
    return concat(ePublic, body);
  }

  readMessage1(message: Uint8Array): Uint8Array {
    if (this.initiator) throw new Error('Ignis: only the responder reads message 1');
    if (message.length < 32) throw new Error('Ignis: message 1 too short');
    this.remoteEphemeral = message.slice(0, 32);
    this.mixHash(this.remoteEphemeral);
    const body = message.slice(32);
    const payload = this.decrypt(body);
    this.mixHash(body);
    return payload;
  }

  // ---- message 2: <- e, ee, s, es ----
  writeMessage2(payload: Uint8Array): Uint8Array {
    if (this.initiator) throw new Error('Ignis: only the responder writes message 2');
    this.ephemeralPrivate ??= x25519GeneratePrivateKey();
    const ePublic = x25519PublicKeyFromPrivate(this.ephemeralPrivate);
    this.mixHash(ePublic);
    this.mixKey(x25519SharedSecret(this.ephemeralPrivate, this.remoteEphemeral!)); // ee
    const sPart = this.encrypt(this.staticPublic);                                  // s
    this.mixHash(sPart);
    this.mixKey(x25519SharedSecret(this.staticPrivate, this.remoteEphemeral!));     // es
    const body = this.encrypt(payload);
    this.mixHash(body);
    return concat(ePublic, sPart, body);
  }

  readMessage2(message: Uint8Array): Uint8Array {
    if (!this.initiator) throw new Error('Ignis: only the initiator reads message 2');
    if (message.length < 64 + 2 * TAG_SIZE) throw new Error('Ignis: message 2 too short');
    this.remoteEphemeral = message.slice(0, 32);
    this.mixHash(this.remoteEphemeral);
    this.mixKey(x25519SharedSecret(this.ephemeralPrivate!, this.remoteEphemeral)); // ee
    const sPart = message.slice(32, 32 + 32 + TAG_SIZE);
    this.remoteStatic = this.decrypt(sPart);                                       // s
    this.mixHash(sPart);
    this.mixKey(x25519SharedSecret(this.ephemeralPrivate!, this.remoteStatic));    // es
    const body = message.slice(32 + 32 + TAG_SIZE);
    const payload = this.decrypt(body);
    this.mixHash(body);
    return payload;
  }

  // ---- message 3: -> s, se, pq ----
  writeMessage3(payload: Uint8Array): Uint8Array {
    if (!this.initiator) throw new Error('Ignis: only the initiator writes message 3');
    if (!this.pqRemoteStatic) throw new Error('Ignis: peer PQ public key is required');
    const sPart = this.encrypt(this.staticPublic);                                  // s
    this.mixHash(sPart);
    this.mixKey(x25519SharedSecret(this.staticPrivate, this.remoteEphemeral!));     // se
    const { sharedSecret: pqSecret, ciphertext: pqCiphertext } = xwingEncapsulate(this.pqRemoteStatic); // pq
    this.mixKey(pqSecret);
    const body = this.encrypt(payload);
    this.mixHash(body);
    return concat(sPart, pqCiphertext, body);
  }

  readMessage3(message: Uint8Array): Uint8Array {
    if (this.initiator) throw new Error('Ignis: only the responder reads message 3');
    const sPartLen = 32 + TAG_SIZE;
    if (message.length < sPartLen + 1120 + TAG_SIZE) throw new Error('Ignis: message 3 too short');
    const sPart = message.slice(0, sPartLen);
    this.remoteStatic = this.decrypt(sPart);                                       // s
    this.mixHash(sPart);
    this.mixKey(x25519SharedSecret(this.ephemeralPrivate!, this.remoteStatic));    // se
    const pqCiphertext = message.slice(sPartLen, sPartLen + 1120);
    const pqSecret = xwingDecapsulate(this.pqStatic, pqCiphertext);                // pq
    this.mixKey(pqSecret);
    const body = message.slice(sPartLen + 1120);
    const payload = this.decrypt(body);
    this.mixHash(body);
    return payload;
  }

  /** (sendingKey, receivingKey) для инициатора; у отвечающего наоборот. */
  split(): [Uint8Array, Uint8Array] {
    const [k1, k2] = hkdfDeriveTwo(this.ck, new Uint8Array(0));
    return this.initiator ? [k1, k2] : [k2, k1];
  }

  /**
   * REST-ключ Ignis Cloud: HKDF-SHA256(ck, salt="ignis-rest-v1", info="", 32).
   * ck не мутируется split(), поэтому доступен и после хендшейка.
   */
  exportRestKey(): Uint8Array {
    return hkdfDeriveKey(this.ck, 32, new TextEncoder().encode('ignis-rest-v1'), new Uint8Array(0));
  }

  // ---- сериализация недоигранного хендшейка ----

  exportPendingState(): Uint8Array {
    const flag = (present: boolean): Uint8Array => new Uint8Array([present ? 1 : 0]);
    const len = (data: Uint8Array | null): Uint8Array => {
      if (!data) return new Uint8Array(0);
      const l = new Uint8Array(4);
      new DataView(l.buffer).setUint32(0, data.length, true);
      return concat(l, data);
    };
    const n = new Uint8Array(8);
    new DataView(n.buffer).setBigUint64(0, this.cipherNonce, true);
    return concat(
      new Uint8Array([1, this.initiator ? 1 : 0]),
      this.h, this.ck,
      flag(!!this.cipherKey), len(this.cipherKey), n,
      flag(!!this.ephemeralPrivate), len(this.ephemeralPrivate),
      flag(!!this.remoteEphemeral), len(this.remoteEphemeral),
      flag(!!this.remoteStatic), len(this.remoteStatic),
      flag(!!this.pqRemoteStatic), len(this.pqRemoteStatic),
    );
  }

  static importPendingState(staticPrivate: Uint8Array, pqStatic: XWingKeyPair, blob: Uint8Array): IgnisHandshake {
    const view = new DataView(blob.buffer, blob.byteOffset, blob.byteLength);
    let o = 0;
    const byte = (): number => blob[o++];
    const bytes = (n: number): Uint8Array => { const r = blob.slice(o, o + n); o += n; return r; };
    const lenBytes = (): Uint8Array | null => {
      const l = view.getUint32(o, true); o += 4;
      return l === 0 ? null : bytes(l);
    };
    if (byte() !== 1) throw new Error('Ignis: unsupported handshake state version');
    const initiator = byte() === 1;
    const hs = new IgnisHandshake(initiator, staticPrivate, pqStatic, null);
    hs.h = bytes(32);
    hs.ck = bytes(32);
    if (byte() === 1) {
      hs.cipherKey = lenBytes()!;
      hs.cipherNonce = view.getBigUint64(o, true); o += 8;
    } else {
      o += 8;
    }
    if (byte() === 1) hs.ephemeralPrivate = lenBytes()!;
    if (byte() === 1) hs.remoteEphemeral = lenBytes()!;
    if (byte() === 1) hs.remoteStatic = lenBytes()!;
    if (byte() === 1) hs.pqRemoteStatic = lenBytes()!;
    return hs;
  }
}

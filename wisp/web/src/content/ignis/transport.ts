/**
 * Noise-канал клиент↔сервер (протокол Ignis-v1, клиент = инициатор):
 * XX-хендшейк + XWing к статическим ключам сервера, транспортные
 * фреймы XChaCha20-Poly1305: base64(nonce24 || ciphertext || tag).
 * Совместим с NoiseTransport на сервере (Java).
 */
import { aeadDecrypt, aeadEncrypt, x25519GeneratePrivateKey, xwingGenerate } from './crypto';
import { IgnisHandshake } from './handshake';

const toB64 = (data: Uint8Array): string => {
  let binary = '';
  for (let i = 0; i < data.length; i++) binary += String.fromCharCode(data[i]);
  return btoa(binary);
};

const fromB64 = (value: string): Uint8Array => {
  const binary = atob(value);
  const out = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) out[i] = binary.charCodeAt(i);
  return out;
};

export interface ServerKeyBundle {
  x25519Pub: string;
  xwingPub: string;
}

export class NoiseClientTransport {
  private handshake: IgnisHandshake | null;
  private sending: Uint8Array | null = null;
  private receiving: Uint8Array | null = null;
  private restKeyBytes: Uint8Array | null = null;

  /** base64 message1 для frame {"type":"noise.init"} */
  readonly m1: string;

  constructor(serverX25519Pub: Uint8Array, serverXwingPub: Uint8Array) {
    // статические ключи клиента эфемерны: аутентификация транспорта — по токену WS
    const staticPrivate = x25519GeneratePrivateKey();
    const pq = xwingGenerate();
    const handshake = IgnisHandshake.createInitiator(staticPrivate, serverX25519Pub, pq, serverXwingPub);
    this.handshake = handshake;
    this.m1 = toB64(handshake.writeMessage1(new Uint8Array(0)));
  }

  /** Обрабатывает noise.accept (m2), возвращает base64 message3 для {"type":"noise.fin"}. */
  accept(m2: string): string {
    const handshake = this.handshake;
    if (!handshake) throw new Error('noise: handshake already finished');
    handshake.readMessage2(fromB64(m2));
    const m3 = handshake.writeMessage3(new Uint8Array(0));
    // Ignis Cloud: ключ REST-шифрования из chain key, до уничтожения хендшейка
    this.restKeyBytes = handshake.exportRestKey();
    const [k1, k2] = handshake.split();
    this.sending = k1;
    this.receiving = k2;
    this.handshake = null;
    return toB64(m3);
  }

  get ready(): boolean {
    return this.sending !== null;
  }

  /** REST-ключ Ignis Cloud (null, пока хендшейк не завершён). */
  get restKey(): Uint8Array | null {
    return this.restKeyBytes;
  }

  /** Шифрует JSON-событие серверу; null если канал не готов. */
  seal(json: string): string | null {
    if (!this.sending) return null;
    const nonce = new Uint8Array(24);
    crypto.getRandomValues(nonce);
    const ciphertext = aeadEncrypt(this.sending, nonce, new TextEncoder().encode(json), new Uint8Array(0));
    const frame = new Uint8Array(24 + ciphertext.length);
    frame.set(nonce, 0);
    frame.set(ciphertext, 24);
    return toB64(frame);
  }

  /** Расшифровывает {"type":"ne"} фрейм сервера; null при повреждении. */
  open(data: string): string | null {
    if (!this.receiving) return null;
    let frame: Uint8Array;
    try {
      frame = fromB64(data);
    } catch {
      return null;
    }
    if (frame.length < 40) return null;
    try {
      const plain = aeadDecrypt(this.receiving, frame.slice(0, 24), frame.slice(24), new Uint8Array(0));
      return new TextDecoder().decode(plain);
    } catch {
      return null;
    }
  }
}

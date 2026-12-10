/**
 * Криптопримитивы Ignis — побайтово совместимы с Wisp.Ignis (C#).
 * X25519 (@noble/curves), XChaCha20-Poly1305 (@noble/ciphers), HKDF-SHA256,
 * SHA3-256 (@noble/hashes), XWing = ML-KEM-768 + X25519 (@noble/post-quantum).
 */
import { x25519 } from '@noble/curves/ed25519.js';
import { xchacha20poly1305 } from '@noble/ciphers/chacha.js';
import { hkdf } from '@noble/hashes/hkdf.js';
import { hmac } from '@noble/hashes/hmac.js';
import { sha256 } from '@noble/hashes/sha2.js';
import { sha3_256 } from '@noble/hashes/sha3.js';
import { ml_kem768 } from '@noble/post-quantum/ml-kem.js';

export const X25519_KEY_SIZE = 32;
export const XWING_PUBLIC_KEY_SIZE = 1216;   // 1184 (ML-KEM-768 ek) + 32
export const XWING_CIPHERTEXT_SIZE = 1120;   // 1088 (ML-KEM-768 ct) + 32
export const XWING_PRIVATE_KEY_SIZE = 3648;  // 2400 (dk) + 32 (x25519 priv) + 1216 (pk)
const MLKEM_EK_SIZE = 1184;
const MLKEM_CT_SIZE = 1088;
const MLKEM_DK_SIZE = 2400;

export function x25519GeneratePrivateKey(): Uint8Array {
  return x25519.keygen().secretKey;
}

export function x25519PublicKeyFromPrivate(priv: Uint8Array): Uint8Array {
  return x25519.getPublicKey(priv);
}

export function x25519SharedSecret(priv: Uint8Array, pub: Uint8Array): Uint8Array {
  return x25519.getSharedSecret(priv, pub);
}

export function hkdfDeriveKey(ikm: Uint8Array, length: number, salt: Uint8Array | null, info: Uint8Array | null): Uint8Array {
  return hkdf(sha256, ikm, salt ?? new Uint8Array(0), info ?? new Uint8Array(0), length);
}

/** Noise-style split: два независимых 32-байтных ключа из chain key. */
export function hkdfDeriveTwo(ikm: Uint8Array, salt: Uint8Array | null): [Uint8Array, Uint8Array] {
  const okm = hkdf(sha256, ikm, salt ?? new Uint8Array(0), new Uint8Array(0), 64);
  return [okm.slice(0, 32), okm.slice(32, 64)];
}

export function sha3_256_hash(data: Uint8Array): Uint8Array {
  return sha3_256(data);
}

function hmacSha256(key: Uint8Array, data: Uint8Array): Uint8Array {
  return hmac(sha256, key, data);
}

function aeadEncrypt(key: Uint8Array, nonce: Uint8Array, plaintext: Uint8Array, aad: Uint8Array): Uint8Array {
  return xchacha20poly1305(key, nonce, aad).encrypt(plaintext);
}

function aeadDecrypt(key: Uint8Array, nonce: Uint8Array, ciphertext: Uint8Array, aad: Uint8Array): Uint8Array {
  return xchacha20poly1305(key, nonce, aad).decrypt(ciphertext);
}

/** 24-байтный nonce XChaCha: 16 нулей + LE64(n). Совпадает с C# CipherState.Nonce. */
export function ratchetNonce(n: bigint): Uint8Array {
  const nonce = new Uint8Array(24);
  const view = new DataView(nonce.buffer);
  view.setBigUint64(16, n, true);
  return nonce;
}

// ---- XWing (гибрид ML-KEM-768 + X25519, комбинатор SHA3-256) ----

export interface XWingKeyPair {
  publicKey: Uint8Array;
  /** dk = mlKem dk || x25519 priv || publicKey (формат Wisp.Ignis). */
  decapsulationKey: Uint8Array;
}

export function xwingGenerate(): XWingKeyPair {
  const mlkem = ml_kem768.keygen();
  const xPriv = x25519GeneratePrivateKey();
  const xPub = x25519PublicKeyFromPrivate(xPriv);
  const publicKey = new Uint8Array(MLKEM_EK_SIZE + 32);
  publicKey.set(mlkem.publicKey, 0);
  publicKey.set(xPub, MLKEM_EK_SIZE);
  const decapsulationKey = new Uint8Array(XWING_PRIVATE_KEY_SIZE);
  decapsulationKey.set(mlkem.secretKey, 0);
  decapsulationKey.set(xPriv, MLKEM_DK_SIZE);
  decapsulationKey.set(publicKey, MLKEM_DK_SIZE + 32);
  return { publicKey, decapsulationKey };
}

export function xwingImport(decapsulationKey: Uint8Array): XWingKeyPair {
  if (decapsulationKey.length !== XWING_PRIVATE_KEY_SIZE) {
    throw new Error('Ignis: invalid XWing decapsulation key length');
  }
  const publicKey = decapsulationKey.slice(MLKEM_DK_SIZE + 32);
  return { publicKey, decapsulationKey: decapsulationKey.slice() };
}

function xwingCombine(ssM: Uint8Array, ssX: Uint8Array, ctM: Uint8Array, ctX: Uint8Array, pkM: Uint8Array, pkX: Uint8Array): Uint8Array {
  const input = new Uint8Array(ssM.length + ssX.length + ctM.length + ctX.length + pkM.length + pkX.length);
  let o = 0;
  for (const part of [ssM, ssX, ctM, ctX, pkM, pkX]) { input.set(part, o); o += part.length; }
  return sha3_256(input);
}

/** Инкапсуляция к чужому XWing-публичному ключу → (sharedSecret, ciphertext). */
export function xwingEncapsulate(peerPublicKey: Uint8Array): { sharedSecret: Uint8Array; ciphertext: Uint8Array } {
  if (peerPublicKey.length !== XWING_PUBLIC_KEY_SIZE) {
    throw new Error('Ignis: invalid XWing public key length');
  }
  const mlkemEk = peerPublicKey.slice(0, MLKEM_EK_SIZE);
  const peerXPublic = peerPublicKey.slice(MLKEM_EK_SIZE);
  const { cipherText: ctM, sharedSecret: ssM } = ml_kem768.encapsulate(mlkemEk);
  const xPriv = x25519GeneratePrivateKey();
  const ctX = x25519PublicKeyFromPrivate(xPriv);
  const ssX = x25519SharedSecret(xPriv, peerXPublic);
  const sharedSecret = xwingCombine(ssM, ssX, ctM, ctX, mlkemEk, peerXPublic);
  const ciphertext = new Uint8Array(XWING_CIPHERTEXT_SIZE);
  ciphertext.set(ctM, 0);
  ciphertext.set(ctX, MLKEM_CT_SIZE);
  return { sharedSecret, ciphertext };
}

export function xwingDecapsulate(keyPair: XWingKeyPair, ciphertext: Uint8Array): Uint8Array {
  if (ciphertext.length !== XWING_CIPHERTEXT_SIZE) {
    throw new Error('Ignis: invalid XWing ciphertext length');
  }
  const ctM = ciphertext.slice(0, MLKEM_CT_SIZE);
  const ctX = ciphertext.slice(MLKEM_CT_SIZE);
  const ssM = ml_kem768.decapsulate(ctM, keyPair.decapsulationKey.slice(0, MLKEM_DK_SIZE));
  const ssX = x25519SharedSecret(keyPair.decapsulationKey.slice(MLKEM_DK_SIZE, MLKEM_DK_SIZE + 32), ctX);
  const pkM = keyPair.publicKey.slice(0, MLKEM_EK_SIZE);
  const pkX = keyPair.publicKey.slice(MLKEM_EK_SIZE);
  return xwingCombine(ssM, ssX, ctM, ctX, pkM, pkX);
}

export { aeadEncrypt, aeadDecrypt, hmacSha256 };

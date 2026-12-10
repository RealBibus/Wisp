using System.Security.Cryptography;
using System.Text;
using Wisp.Ignis;

int failed = 0;

void Check(string name, bool condition)
{
    Console.WriteLine((condition ? "PASS  " : "FAIL  ") + name);
    if (!condition) failed++;
}

// 1. X25519 against RFC 7748 section 6.1 vectors.
byte[] alicePriv = Convert.FromHexString("77076d0a7318a57d3c16c17251b26645df4c2f87ebc0992ab177fba51db92c2a");
byte[] bobPriv = Convert.FromHexString("5dab087e624a8a4b79e17f8b83800ee66f3bb1292618b6fd1c2f8b27ff88e0eb");
byte[] alicePub = X25519.PublicKeyFromPrivate(alicePriv);
byte[] bobPub = X25519.PublicKeyFromPrivate(bobPriv);
Check("X25519 RFC7748 alice public", alicePub.AsSpan().SequenceEqual(Convert.FromHexString("8520f0098930a754748b7ddcb43ef75a0dbf3a0d26381af4eba4a98eaa9b4e6a").AsSpan()));
Check("X25519 RFC7748 bob public", bobPub.AsSpan().SequenceEqual(Convert.FromHexString("de9edb7d7b7dc1b4d35b61c2ece435373f8343c85b78674dadfc7e146f882b4f").AsSpan()));
Check("X25519 RFC7748 shared secret",
    X25519.SharedSecret(alicePriv, bobPub).AsSpan().SequenceEqual(Convert.FromHexString("4a5d9d5ba4ce2de1728e3bf480350f25e07e21c947d19e3376f09b3c1e161742").AsSpan()));

// 2. XChaCha20-Poly1305 roundtrip and tamper detection.
byte[] aeadKey = RandomNumberGenerator.GetBytes(32);
byte[] nonce = RandomNumberGenerator.GetBytes(24);
byte[] plaintext = Encoding.UTF8.GetBytes("ignis aead test");
byte[] aad = [0x01, 0x02, 0x03];
byte[] aeadCt = XChaCha20Poly1305.Encrypt(aeadKey, nonce, plaintext, aad);
byte[] aeadRt = XChaCha20Poly1305.Decrypt(aeadKey, nonce, aeadCt, aad);
Check("XChaCha20-Poly1305 roundtrip", aeadRt.AsSpan().SequenceEqual(plaintext));
byte[] tampered = (byte[])aeadCt.Clone();
tampered[^1] ^= 0x01;
bool aeadThrew = false;
try { XChaCha20Poly1305.Decrypt(aeadKey, nonce, tampered, aad); }
catch (CryptographicException) { aeadThrew = true; }
Check("XChaCha20-Poly1305 tamper detected", aeadThrew);

// 3a. SHA3-256 (XWing combiner hash) against official vectors.
Check("SHA3-256 empty", Sha3_256.Hash([]).AsSpan().SequenceEqual(Convert.FromHexString("a7ffc6f8bf1ed76651c14756a061d662f580ff4de43b49fa82d80a4b80f8434a").AsSpan()));
Check("SHA3-256 abc", Sha3_256.Hash("abc"u8.ToArray()).AsSpan().SequenceEqual(Convert.FromHexString("3a985da74fe225b2045c172d6bd390bd855f086e3e9d525b46bfe24511431532").AsSpan()));

// 3. XWing hybrid KEM.
using XWingKeyPair pqA = XWingKeyPair.Generate();
(byte[] pqSecret, byte[] pqCt) = XWingKeyPair.Encapsulate(pqA.PublicKey);
byte[] pqSecret2 = pqA.Decapsulate(pqCt);
Check("XWing encapsulation roundtrip", pqSecret.AsSpan().SequenceEqual(pqSecret2));
using XWingKeyPair pqB = XWingKeyPair.Generate();
byte[] pqWrong = pqB.Decapsulate(pqCt);
Check("XWing decapsulation is key-bound", !pqWrong.AsSpan().SequenceEqual(pqSecret));
using XWingKeyPair pqImport = XWingKeyPair.Import(pqA.DecapsulationKey);
Check("XWing import/export roundtrip", pqImport.Decapsulate(pqCt).AsSpan().SequenceEqual(pqSecret));

// 4. Ignis handshake: Noise XX + XWing, both directions complete to the same keys.
using XWingKeyPair pqServer = XWingKeyPair.Generate();
byte[] clientStaticPriv = X25519.GeneratePrivateKey();
byte[] clientStaticPub = X25519.PublicKeyFromPrivate(clientStaticPriv);
byte[] serverStaticPriv = X25519.GeneratePrivateKey();
byte[] serverStaticPub = X25519.PublicKeyFromPrivate(serverStaticPriv);

byte[] prologue = Encoding.UTF8.GetBytes("wisp-chat-42");

IgnisHandshake clientHs = IgnisHandshake.CreateInitiator(clientStaticPriv, serverStaticPub, pqServer, pqServer.PublicKey);
IgnisHandshake serverHs = IgnisHandshake.CreateResponder(serverStaticPriv, pqServer);

byte[] m1 = clientHs.WriteMessage1("hello server"u8.ToArray());
byte[] m1Payload = serverHs.ReadMessage1(m1);
byte[] m2 = serverHs.WriteMessage2("hello client"u8.ToArray());
byte[] m2Payload = clientHs.ReadMessage2(m2);
byte[] m3 = clientHs.WriteMessage3("final"u8.ToArray());
byte[] m3Payload = serverHs.ReadMessage3(m3);

Check("handshake msg1 payload", Encoding.UTF8.GetString(m1Payload) == "hello server");
Check("handshake msg2 payload", Encoding.UTF8.GetString(m2Payload) == "hello client");
Check("handshake msg3 payload", Encoding.UTF8.GetString(m3Payload) == "final");
Check("handshake server sees client static",
    serverHs.RemoteStaticKey.AsSpan().SequenceEqual(clientStaticPub));
Check("handshake client sees server static",
    clientHs.RemoteStaticKey.AsSpan().SequenceEqual(serverStaticPub));
Check("handshake hash matches", clientHs.HandshakeHash.AsSpan().SequenceEqual(serverHs.HandshakeHash));

(byte[] clientSend, byte[] clientRecv) = clientHs.Split();
(byte[] serverSend, byte[] serverRecv) = serverHs.Split();
Check("split: send/recv keys match", clientSend.AsSpan().SequenceEqual(serverRecv) && clientRecv.AsSpan().SequenceEqual(serverSend));

// 5. Double Ratchet: alternating directions, ratchet steps, out-of-order delivery.
// Root key comes from the handshake split; initiator ratchets from the server static key,
// responder from its own handshake static key (both derive DH(client_eph, server_static)).
byte[] rootKey = Hkdf.DeriveKey([.. clientSend, .. clientRecv], 32, [], []);
byte[] initRatchetPriv = X25519.GeneratePrivateKey();

DoubleRatchet sender = DoubleRatchet.InitSender(rootKey, initRatchetPriv, serverStaticPub);
DoubleRatchet receiver = DoubleRatchet.InitReceiver(rootKey, serverStaticPriv);

byte[] env1 = sender.Encrypt("msg #1"u8);
byte[] env2 = sender.Encrypt("msg #2"u8);
byte[] env3 = sender.Encrypt("msg #3"u8);
Check("ratchet #2", Encoding.UTF8.GetString(receiver.Decrypt(env2)) == "msg #2");
Check("ratchet #1 (out-of-order)", Encoding.UTF8.GetString(receiver.Decrypt(env1)) == "msg #1");
Check("ratchet #3", Encoding.UTF8.GetString(receiver.Decrypt(env3)) == "msg #3");

// Reply: triggers the DH ratchet on both sides.
byte[] reply1 = receiver.Encrypt("reply #1"u8);
byte[] reply2 = receiver.Encrypt("reply #2"u8);
Check("ratchet reply #1", Encoding.UTF8.GetString(sender.Decrypt(reply1)) == "reply #1");
Check("ratchet reply #2", Encoding.UTF8.GetString(sender.Decrypt(reply2)) == "reply #2");

byte[] env4 = sender.Encrypt("after ratchet"u8);
Check("ratchet forward after reply", Encoding.UTF8.GetString(receiver.Decrypt(env4)) == "after ratchet");

byte[] env5 = sender.Encrypt("second ratchet"u8);
Check("ratchet #5", Encoding.UTF8.GetString(receiver.Decrypt(env5)) == "second ratchet");

bool ratchetTamperThrew = false;
byte[] env6 = sender.Encrypt("tamper me"u8);
env6[^1] ^= 0xFF;
try { receiver.Decrypt(env6); }
catch (CryptographicException) { ratchetTamperThrew = true; }
Check("ratchet tamper detected", ratchetTamperThrew);

byte[] env7 = sender.Encrypt("still alive"u8);
Check("ratchet continues after tamper", Encoding.UTF8.GetString(receiver.Decrypt(env7)) == "still alive");

Console.WriteLine(failed == 0 ? "\nALL TESTS PASSED" : $"\n{failed} TEST(S) FAILED");
return failed;

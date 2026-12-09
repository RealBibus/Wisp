/**
 * Подготовка аудио голосового сообщения для серверного движка расшифровки
 * (Vosk). Сервер не умеет декодировать ogg/webm, поэтому клиент декодирует
 * аудио сам и рендерит WAV 16 кГц моно — именно этот формат ждёт сервер.
 */

const MAX_ANALYSIS_SECONDS = 60;

/**
 * Декодирует аудиофайл и рендерит WAV 16 кГц моно для серверного движка
 * распознавания (Vosk).
 */
export async function renderVoiceWav16k(data: ArrayBuffer): Promise<Blob> {
  const AudioCtx = window.AudioContext || (window as unknown as { webkitAudioContext: typeof AudioContext }).webkitAudioContext;
  const probe = new AudioCtx();
  try {
    const decoded = await probe.decodeAudioData(data);
    const seconds = Math.min(decoded.duration, MAX_ANALYSIS_SECONDS);
    // Ресемплируем через OfflineAudioContext ровно в 16000 Гц моно.
    const targetRate = 16000;
    const length = Math.max(1, Math.ceil(seconds * targetRate));
    const offline = new OfflineAudioContext(1, length, targetRate);
    const source = offline.createBufferSource();
    source.buffer = decoded;
    source.connect(offline.destination);
    source.start(0);
    const rendered = await offline.startRendering();
    const samples = rendered.getChannelData(0);
    return encodeWav16k(samples, targetRate);
  } finally {
    void probe.close().catch(() => {});
  }
}

function encodeWav16k(samples: Float32Array, sampleRate: number): Blob {
  const pcm = new Int16Array(samples.length);
  for (let i = 0; i < samples.length; i++) {
    const clamped = Math.max(-1, Math.min(1, samples[i]));
    pcm[i] = Math.round(clamped * 32767);
  }
  const header = new ArrayBuffer(44);
  const view = new DataView(header);
  const writeString = (offset: number, value: string) => {
    for (let i = 0; i < value.length; i++) view.setUint8(offset + i, value.charCodeAt(i));
  };
  writeString(0, 'RIFF');
  view.setUint32(4, 36 + pcm.byteLength, true);
  writeString(8, 'WAVE');
  writeString(12, 'fmt ');
  view.setUint32(16, 16, true);
  view.setUint16(20, 1, true);          // PCM
  view.setUint16(22, 1, true);          // mono
  view.setUint32(24, sampleRate, true);
  view.setUint32(28, sampleRate * 2, true);
  view.setUint16(32, 2, true);
  view.setUint16(34, 16, true);
  writeString(36, 'data');
  view.setUint32(40, pcm.byteLength, true);
  return new Blob([header, pcm.buffer], { type: 'audio/wav' });
}

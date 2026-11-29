import type {
  CallLogPayload,
  MediaPayload,
  MessageDto,
  PollPayload,
  VoicePayload,
} from './types';

export function parseJson(text: string | null | undefined): any | null {
  if (!text) return null;
  try {
    return JSON.parse(text);
  } catch {
    return null;
  }
}

function unwrap(raw: any): any {
  if (!raw || typeof raw !== 'object') return null;
  return raw.media || raw.payload || raw;
}

export function parseVoice(message: MessageDto): VoicePayload | null {
  const value = unwrap(parseJson(message.text));
  if (!value) return null;
  const path = value.url || value.path;
  if (typeof path !== 'string' || !path) return null;
  return { url: path, durationSec: Number(value.durationSec) || 0 };
}

export function parseMedia(message: MessageDto): MediaPayload | null {
  const value = unwrap(parseJson(message.text));
  if (!value) return null;
  const url = value.url || value.path;
  if (typeof url !== 'string' || !url) return null;
  return {
    url,
    fileName: value.fileName || value.filename || 'attachment',
    sizeBytes: Number(value.sizeBytes || value.size) || 0,
    mime: value.mime || value.contentType || '',
  };
}

export function parsePoll(message: MessageDto): PollPayload | null {
  const raw = parseJson(message.text);
  const value = unwrap(raw) || raw;
  if (!value || typeof value !== 'object') return null;
  const id = value.pollId || value.id;
  if (!id) return null;
  return {
    ...value,
    id,
    pollId: id,
    question: value.question || value.text || 'Poll',
    options: Array.isArray(value.options) ? value.options : [],
  };
}

export function parseCallLog(message: MessageDto): CallLogPayload {
  const value = unwrap(parseJson(message.text)) || {};
  return {
    status: value.status || 'ended',
    durationSec: Number(value.durationSec) || 0,
  };
}

export function formatDuration(totalSeconds: number): string {
  const seconds = Math.max(0, Math.round(totalSeconds || 0));
  const minutes = Math.floor(seconds / 60);
  const rest = seconds % 60;
  return `${minutes}:${rest.toString().padStart(2, '0')}`;
}

export function formatClock(value?: string | null): string {
  if (!value) return '';
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return '';
  return date.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
}

export function formatDay(value?: string | null): string {
  if (!value) return '';
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return '';
  const today = new Date();
  const yesterday = new Date(today);
  yesterday.setDate(today.getDate() - 1);
  const same = (a: Date, b: Date) => a.toDateString() === b.toDateString();
  if (same(date, today)) return 'Today';
  if (same(date, yesterday)) return 'Yesterday';
  return date.toLocaleDateString([], { day: 'numeric', month: 'long', year: 'numeric' });
}

export function isImageFile(file: File): boolean {
  return /^image\/(jpeg|png|gif|webp|bmp)/i.test(file.type);
}

export function isVideoFile(file: File): boolean {
  return /^video\//i.test(file.type);
}

/** Mirrors the WPF uploader: GIFs stay animated, other images become JPEG. */
export async function prepareUpload(file: File, maxDimension: number): Promise<File> {
  if (!isImageFile(file) || /^image\/gif/i.test(file.type)) return file;
  const objectUrl = URL.createObjectURL(file);
  try {
    const image = new Image();
    await new Promise<void>((resolve, reject) => {
      image.onload = () => resolve();
      image.onerror = () => reject(new Error('Cannot decode image.'));
      image.src = objectUrl;
    });
    const scale = Math.min(1, maxDimension / Math.max(image.naturalWidth, image.naturalHeight));
    const width = Math.max(1, Math.round(image.naturalWidth * scale));
    const height = Math.max(1, Math.round(image.naturalHeight * scale));
    const canvas = document.createElement('canvas');
    canvas.width = width;
    canvas.height = height;
    const context = canvas.getContext('2d');
    if (!context) return file;
    context.drawImage(image, 0, 0, width, height);
    const blob = await new Promise<Blob | null>((resolve) => canvas.toBlob(resolve, 'image/jpeg', 0.82));
    if (!blob) return file;
    const name = file.name.replace(/\.[^.]+$/, '') + '.jpg';
    return new File([blob], name, { type: 'image/jpeg' });
  } catch {
    return file;
  } finally {
    URL.revokeObjectURL(objectUrl);
  }
}

export async function downloadFile(url: string, fileName: string): Promise<void> {
  const response = await fetch(url);
  if (!response.ok) throw new Error('Download failed.');
  const blob = await response.blob();
  const link = document.createElement('a');
  link.href = URL.createObjectURL(blob);
  link.download = fileName || 'attachment';
  document.body.appendChild(link);
  link.click();
  link.remove();
  setTimeout(() => URL.revokeObjectURL(link.href), 5000);
}

export function voiceListenedKey(messageId: string): string {
  return 'goping.voice.listened.' + messageId;
}

export function wasVoiceListened(messageId: string): boolean {
  try {
    return localStorage.getItem(voiceListenedKey(messageId)) === '1';
  } catch {
    return false;
  }
}

export function markVoiceListened(messageId: string): void {
  try {
    localStorage.setItem(voiceListenedKey(messageId), '1');
  } catch {
    // storage is optional
  }
}

const VOICE_SPEED_KEY = 'goping.voice.speed';
export const VOICE_SPEED_EVENT = 'goping-voice-speed';

export const VOICE_SPEEDS = [1, 1.25, 1.5, 2, 3, 4];

/** Скорость общая для всех голосовых — как в Telegram. */
export function getVoiceSpeed(_messageId?: string): number {
  try {
    const value = Number(localStorage.getItem(VOICE_SPEED_KEY) || 1);
    return VOICE_SPEEDS.includes(value) ? value : 1;
  } catch {
    return 1;
  }
}

export function subscribeVoiceSpeed(listener: (speed: number) => void): () => void {
  const handler = (event: Event) => listener((event as CustomEvent<number>).detail);
  window.addEventListener(VOICE_SPEED_EVENT, handler);
  return () => window.removeEventListener(VOICE_SPEED_EVENT, handler);
}

export function setVoiceSpeed(speed: number): void {
  try {
    localStorage.setItem(VOICE_SPEED_KEY, String(speed));
  } catch {
    // storage is optional
  }
  window.dispatchEvent(new CustomEvent<number>(VOICE_SPEED_EVENT, { detail: speed }));
}

export function cycleVoiceSpeed(speed: number): number {
  const index = VOICE_SPEEDS.findIndex((value) => Math.abs(value - speed) < 0.01);
  return VOICE_SPEEDS[(index + 1) % VOICE_SPEEDS.length];
}

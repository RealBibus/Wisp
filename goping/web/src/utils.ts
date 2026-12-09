import type {
  CallLogPayload,
  ChatDto,
  MediaPayload,
  MessageDto,
  PollPayload,
  VoicePayload,
} from './types';

export interface PresenceInfo {
  online: boolean;
  status?: string;
  lastSeenAt?: string;
  statusUntil?: string;
}

/* ---------- Presence texts: same labels and aging as the desktop client ---------- */

const STATUS_COLORS: Record<string, string> = {
  online: '#3DD68C',
  idle: '#F0B232',
  dnd: '#F23F43',
  invisible: '#80848E',
  offline: '#80848E',
};

export function statusColor(status?: string | null): string {
  return STATUS_COLORS[status || 'offline'] || STATUS_COLORS.offline;
}

function lastSeenText(lastSeenAt?: string | null): string {
  if (!lastSeenAt) return 'Last seen recently';
  const delta = Date.now() - Date.parse(lastSeenAt);
  // "Just now" only for the first minute — after that show the real age,
  // otherwise an invisible user looks permanently "just now" for 5 minutes.
  if (!Number.isFinite(delta) || delta < 60_000) return 'Last seen just now';
  if (delta < 3_600_000) return `Last seen ${Math.floor(delta / 60_000)}m ago`;
  if (delta < 86_400_000) return `Last seen ${Math.floor(delta / 3_600_000)}h ago`;
  return `Last seen ${new Date(lastSeenAt).toLocaleDateString(undefined, { day: 'numeric', month: 'short' })}`;
}

/** Header/profile status line for a chat's peer, mirroring the desktop client. */
export function peerStatusText(chat: ChatDto, live?: PresenceInfo): string {
  if (chat.peerTyping) return 'typing…';
  let status = live?.status || chat.peerStatus || '';
  const until = live?.statusUntil;
  if (status && until && Date.parse(until) <= Date.now()) status = '';
  const online = live ? live.online : !!chat.peerOnline;
  switch (status) {
    case 'online': return 'Online';
    case 'idle': return 'Idle';
    case 'dnd': return 'Do Not Disturb';
    case 'invisible': return 'Invisible';
    default: return online ? 'Online' : lastSeenText(live?.lastSeenAt || chat.peerLastSeenAt);
  }
}

export function peerStatusColor(chat: ChatDto, live?: PresenceInfo): string {
  let status = live?.status || chat.peerStatus || '';
  const until = live?.statusUntil;
  if (status && until && Date.parse(until) <= Date.now()) status = '';
  const online = live ? live.online : !!chat.peerOnline;
  return statusColor(online ? (status || 'online') : (status || 'offline'));
}

/* ---------- Time-of-day greeting for the empty chat area ---------- */

const GREETINGS: Array<[fromHour: number, toHour: number, lines: string[]]> = [
  [5, 11, ['Good morning', 'Rise and shine']],
  [11, 17, ['Good afternoon', 'What a beautiful day', 'Good day']],
  [17, 22, ['Good evening', 'A cozy evening to you']],
  [22, 24, ['Good night', 'Late evening, huh']],
  [0, 5, ['Good night', 'Still awake']],
];

const FUN_SUBTITLES = [
  'Your chats miss you — one of them has been waiting since yesterday.',
  'Silence here… but not for long, right?',
  'A fresh pack of messages is waiting somewhere in the list.',
  'Somewhere out there, someone is about to type to you.',
  'Pick a chat and make someone’s day.',
  'The best conversations start with a single “hi”.',
];

function pick<T>(items: T[]): T {
  return items[Math.floor(Math.random() * items.length)];
}

/** Random greeting matching the current hour, e.g. "Hello, Nick! Good evening". */
export function timeGreeting(nickname?: string | null): { title: string; sub: string } {
  const hour = new Date().getHours();
  const bucket = GREETINGS.find(([from, to]) => hour >= from && hour < to) || GREETINGS[1];
  const name = (nickname || '').trim();
  return {
    title: `${name ? `Hello, ${name}!` : 'Hello!'} ${pick(bucket[2])}!`,
    sub: pick(FUN_SUBTITLES),
  };
}

/** Profile-card hero background by time of day: warm morning, neutral day,
 * dusk evening, cool night (same colors as the desktop card). */
export function heroTimeBackground(): string {
  const hour = new Date().getHours();
  if (hour >= 5 && hour < 11) return 'linear-gradient(135deg, rgba(255, 183, 77, .30), rgba(255, 183, 77, .06))';
  if (hour >= 11 && hour < 17) return 'linear-gradient(135deg, rgba(125, 190, 255, .16), rgba(255, 255, 255, .03))';
  if (hour >= 17 && hour < 22) return 'linear-gradient(135deg, rgba(255, 112, 67, .30), rgba(255, 112, 67, .07))';
  return 'linear-gradient(135deg, rgba(63, 94, 163, .42), rgba(27, 42, 74, .18))';
}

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

/* ---------- App sounds: same wavs as the desktop client ---------- */
type AppSound = 'receive' | 'notify' | 'send';
const soundCache: Partial<Record<AppSound, HTMLAudioElement>> = {};
export function playSound(sound: AppSound): void {
  try {
    let audio = soundCache[sound];
    if (!audio) {
      audio = new Audio(`/sounds/${sound}.wav`);
      audio.volume = 0.7;
      soundCache[sound] = audio;
    }
    audio.currentTime = 0;
    void audio.play().catch(() => { /* autoplay blocked until user gesture */ });
  } catch { /* no audio support */ }
}

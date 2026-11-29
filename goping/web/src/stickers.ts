/**
 * Локальный набор стикеров/эмодзи из папки emojiP (как в desktop-клиенте).
 * Файлы импортируются пользователем через выбор папки и хранятся в IndexedDB,
 * поэтому веб-сборка не тащит за собой ~90 МБ картинок пака.
 */

const DB_NAME = 'goping-stickers';
const STORE = 'stickers';
const DB_VERSION = 1;
const MAP_KEY = 'goping.sticker.map';
export const STICKERS_EVENT = 'goping-stickers-changed';

export interface Sticker {
  number: number;
  url: string;
}

interface StoredSticker {
  number: number;
  blob: Blob;
}

const urls = new Map<number, string>();

function openDb(): Promise<IDBDatabase> {
  return new Promise((resolve, reject) => {
    const request = indexedDB.open(DB_NAME, DB_VERSION);
    request.onupgradeneeded = () => {
      const db = request.result;
      if (!db.objectStoreNames.contains(STORE)) db.createObjectStore(STORE, { keyPath: 'number' });
    };
    request.onsuccess = () => resolve(request.result);
    request.onerror = () => reject(request.error ?? new Error('IndexedDB unavailable'));
  });
}

function requestToPromise<T>(request: IDBRequest<T>): Promise<T> {
  return new Promise((resolve, reject) => {
    request.onsuccess = () => resolve(request.result);
    request.onerror = () => reject(request.error ?? new Error('IndexedDB request failed'));
  });
}

function notify(): void {
  window.dispatchEvent(new Event(STICKERS_EVENT));
}

export function subscribeStickers(listener: () => void): () => void {
  window.addEventListener(STICKERS_EVENT, listener);
  return () => window.removeEventListener(STICKERS_EVENT, listener);
}

/** SVG пака содержит base64 PNG; достаём его напрямую, без внешних библиотек. */
function extractBase64(svg: string): string | null {
  const marker = 'base64,';
  const start = svg.indexOf(marker);
  if (start < 0) return null;
  const from = start + marker.length;
  let end = from;
  while (end < svg.length && !`"'\r\n<>`.includes(svg[end])) end++;
  return svg.slice(from, end).trim() || null;
}

function decodeBase64(value: string): Blob | null {
  try {
    const binary = atob(value);
    const bytes = new Uint8Array(binary.length);
    for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
    return new Blob([bytes], { type: 'image/png' });
  } catch {
    return null;
  }
}

export async function importStickerFolder(files: FileList | File[]): Promise<number> {
  const all = Array.from(files);
  const entries: StoredSticker[] = [];
  let map: Record<number, string> = {};

  for (const file of all) {
    const name = file.name.trim();
    if (/^emoji-map\.txt$/i.test(name)) {
      try {
        const text = await file.text();
        for (const line of text.split(/\r?\n/)) {
          const trimmed = line.trim();
          if (!trimmed || trimmed.startsWith('#')) continue;
          const eq = trimmed.indexOf('=');
          if (eq <= 0) continue;
          const number = Number(trimmed.slice(0, eq).trim());
          const unicode = trimmed.slice(eq + 1).trim();
          if (Number.isInteger(number) && unicode) map[number] = unicode;
        }
      } catch {
        // карта необязательна
      }
      continue;
    }

    const match = /^image\s+(\d+)\.svg$/i.exec(name);
    if (!match) continue;
    try {
      const text = await file.text();
      const base64 = extractBase64(text);
      const blob = base64 ? decodeBase64(base64) : file;
      if (blob) entries.push({ number: Number(match[1]), blob });
    } catch {
      // повреждённый файл пропускаем
    }
  }

  const db = await openDb();
  try {
    await new Promise<void>((resolve, reject) => {
      const tx = db.transaction(STORE, 'readwrite');
      const store = tx.objectStore(STORE);
      store.clear();
      for (const entry of entries) store.put(entry);
      tx.oncomplete = () => resolve();
      tx.onerror = () => reject(tx.error ?? new Error('Failed to save stickers'));
      tx.onabort = () => reject(tx.error ?? new Error('Failed to save stickers'));
    });
  } finally {
    db.close();
  }

  for (const url of urls.values()) URL.revokeObjectURL(url);
  urls.clear();
  try {
    if (Object.keys(map).length) localStorage.setItem(MAP_KEY, JSON.stringify(map));
    else localStorage.removeItem(MAP_KEY);
  } catch {
    // storage is optional
  }
  notify();
  return entries.length;
}

export async function clearStickers(): Promise<void> {
  const db = await openDb();
  try {
    await new Promise<void>((resolve, reject) => {
      const tx = db.transaction(STORE, 'readwrite');
      tx.objectStore(STORE).clear();
      tx.oncomplete = () => resolve();
      tx.onerror = () => reject(tx.error ?? new Error('Failed to clear stickers'));
    });
  } finally {
    db.close();
  }
  for (const url of urls.values()) URL.revokeObjectURL(url);
  urls.clear();
  try { localStorage.removeItem(MAP_KEY); } catch { /* optional */ }
  notify();
}

export async function listStickers(): Promise<Sticker[]> {
  let stored: StoredSticker[] = [];
  try {
    const db = await openDb();
    try {
      const tx = db.transaction(STORE, 'readonly');
      stored = await requestToPromise(tx.objectStore(STORE).getAll() as IDBRequest<StoredSticker[]>);
    } finally {
      db.close();
    }
  } catch {
    return [];
  }
  const result = stored
    .filter((entry) => Number.isInteger(entry.number) && entry.blob)
    .sort((a, b) => a.number - b.number)
    .map((entry) => {
      let url = urls.get(entry.number);
      if (!url) {
        url = URL.createObjectURL(entry.blob);
        urls.set(entry.number, url);
      }
      return { number: entry.number, url };
    });
  return result;
}

export function stickerUrl(number: number): string | undefined {
  return urls.get(number);
}

export function getStickerMap(): Map<string, number> {
  const result = new Map<string, number>();
  try {
    const raw = localStorage.getItem(MAP_KEY);
    if (!raw) return result;
    const parsed = JSON.parse(raw) as Record<string, string>;
    for (const [key, value] of Object.entries(parsed)) {
      if (value) result.set(value, Number(key));
    }
  } catch {
    // ignore
  }
  return result;
}





const MEDIA_CACHE = 'wisp-media-v1';
const blobUrls = new Map<string, string>();

// Экземпляр ApiClient (заголовки и расшифровка Ignis Cloud). Регистрируется из App.
type CloudApi = {
  cloudMediaHeaders(): Record<string, string>;
  openCloudMedia(method: string, url: string, text: string): string;
};
let cloudApi: CloudApi | null = null;

export function setMediaCacheApi(client: CloudApi | null): void {
  cloudApi = client;
}

async function openCache(): Promise<Cache | null> {
  try { return 'caches' in window ? await caches.open(MEDIA_CACHE) : null; }
  catch { return null; }
}

export async function cachedMediaUrl(url: string): Promise<string> {
  if (!url || !/^https?:|^\/|\.\.\//.test(url) === false) return url;
  if (!url) return url;
  const existing = blobUrls.get(url);
  if (existing) return existing;
  const cache = await openCache();
  if (!cache) return url;
  try {
    let response = await cache.match(url);
    if (!response) {
      // Ignis Cloud: сессионные заголовки, чтобы сервер упаковал ответ в ign2.
      const headers = cloudApi?.cloudMediaHeaders() || {};
      response = await fetch(url, Object.keys(headers).length ? { headers } : undefined);
      if (!response.ok) return url;
      // Расшифровываем до записи в кэш: на диске и в blob — уже открытые данные.
      let body = await response.text();
      if (body.startsWith('ign2:') && cloudApi) {
        body = cloudApi.openCloudMedia('GET', url, body);
        response = new Response(body, {
          status: response.status,
          headers: { 'Content-Type': response.headers.get('content-type') || 'application/octet-stream' },
        });
      }
      await cache.put(url, response.clone());
    }
    const blob = await response.blob();
    const blobUrl = URL.createObjectURL(blob);
    blobUrls.set(url, blobUrl);
    return blobUrl;
  } catch {
    return url;
  }
}

export async function measureMediaCache(): Promise<number> {
  const cache = await openCache();
  if (!cache) return 0;
  let total = 0;
  try {
    const requests = await cache.keys();
    for (const request of requests) {
      const response = await cache.match(request);
      if (response) total += Number(response.headers.get('content-length') || 0) || (await response.clone().blob()).size;
    }
  } catch {   }
  return total;
}

export async function clearMediaCache(): Promise<void> {
  for (const blobUrl of blobUrls.values()) URL.revokeObjectURL(blobUrl);
  blobUrls.clear();
  try { if ('caches' in window) await caches.delete(MEDIA_CACHE); } catch {   }
}


export function clearSystemCache(): void {
  try {
    for (let i = localStorage.length - 1; i >= 0; i--) {
      const key = localStorage.key(i);
      if (key?.startsWith('wisp.voice.')) localStorage.removeItem(key);
    }
  } catch {   }
}



import { useEffect, useState } from 'react';
export function useCachedUrl(url: string | null | undefined): string {
  const [resolved, setResolved] = useState<string>(url || '');
  useEffect(() => {
    let active = true;
    if (!url) { setResolved(''); return; }
    setResolved(url);
    void cachedMediaUrl(url).then((value) => { if (active) setResolved(value); });
    return () => { active = false; };
  }, [url]);
  return resolved;
}

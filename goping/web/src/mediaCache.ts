/* Media cache through the Cache API — the web equivalent of the desktop
   MediaImageService sidecar cache: media fetched once is served from the
   cache on later chat opens instead of being re-downloaded. */

const MEDIA_CACHE = 'goping-media-v1';
const blobUrls = new Map<string, string>(); // request url -> blob url (per session)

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
      response = await fetch(url);
      if (!response.ok) return url;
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
  } catch { /* cache unavailable */ }
  return total;
}

export async function clearMediaCache(): Promise<void> {
  for (const blobUrl of blobUrls.values()) URL.revokeObjectURL(blobUrl);
  blobUrls.clear();
  try { if ('caches' in window) await caches.delete(MEDIA_CACHE); } catch { /* ignore */ }
}

/** System cache: session-scoped state we own (voice marks, prefs cache). */
export function clearSystemCache(): void {
  try {
    for (let i = localStorage.length - 1; i >= 0; i--) {
      const key = localStorage.key(i);
      if (key?.startsWith('goping.voice.')) localStorage.removeItem(key);
    }
  } catch { /* private mode */ }
}

/* React hook: resolves a media URL through the cache, falls back to the
   original url while loading or when the Cache API is unavailable. */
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

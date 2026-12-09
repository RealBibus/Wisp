import { useEffect, useState } from 'react';
import type { ApiClient } from '../api';
import type { LinkPreviewDto } from '../types';

interface Props {
  api: ApiClient;
  text: string;
  own: boolean;
}

const previewCache = new Map<string, LinkPreviewDto | null>();
const pendingRequests = new Map<string, Promise<LinkPreviewDto | null>>();

/**
 * Mirrors the desktop fallback: maxresdefault.jpg is missing for many videos,
 * so try the 16:9 mqdefault/hqdefault sizes before giving up on the thumbnail.
 */
function thumbCandidates(thumbnail: string): string[] {
  const match = thumbnail.match(/^(https:\/\/i\.ytimg\.com\/vi\/[^/]+\/)maxresdefault\.jpg$/);
  if (!match) return [thumbnail];
  return [`${match[1]}mqdefault.jpg`, `${match[1]}hqdefault.jpg`, thumbnail];
}

/** First http(s) URL inside a message, trimmed the same way RichText trims links. */
export function firstLink(text: string | null | undefined): string | null {
  if (!text) return null;
  const match = text.match(/https?:\/\/[^\s]+/);
  if (!match) return null;
  let url = match[0];
  for (;;) {
    const last = url[url.length - 1];
    if (last === undefined) break;
    if (".,;:!?*'\"…".includes(last)) { url = url.slice(0, -1); continue; }
    if (last === ')' && !url.includes('(')) { url = url.slice(0, -1); continue; }
    if (last === ']' && !url.includes('[')) { url = url.slice(0, -1); continue; }
    if (last === '}' && !url.includes('{')) { url = url.slice(0, -1); continue; }
    break;
  }
  return url.length > 8 ? url : null;
}

async function loadPreview(api: ApiClient, url: string): Promise<LinkPreviewDto | null> {
  if (previewCache.has(url)) return previewCache.get(url) ?? null;
  const pending = pendingRequests.get(url);
  if (pending) return pending;
  const request = api.linkPreview(url)
    .then((preview) => {
      previewCache.set(url, preview);
      return preview;
    })
    .catch(() => {
      previewCache.set(url, null);
      return null;
    })
    .finally(() => pendingRequests.delete(url));
  pendingRequests.set(url, request);
  return request;
}

export function LinkPreview({ api, text, own }: Props) {
  const url = firstLink(text);
  const [preview, setPreview] = useState<LinkPreviewDto | null>(() => (url ? previewCache.get(url) ?? null : null));
  const [thumbIndex, setThumbIndex] = useState(0);

  useEffect(() => {
    setThumbIndex(0);
    if (!url) {
      setPreview(null);
      return;
    }
    let active = true;
    const cached = previewCache.get(url);
    if (cached !== undefined) {
      setPreview(cached);
      return;
    }
    setPreview(null);
    void loadPreview(api, url).then((result) => {
      if (active) setPreview(result);
    });
    return () => { active = false; };
  }, [api, url]);

  if (!url || !preview) return null;

  const thumbList = preview.thumbnail ? thumbCandidates(preview.thumbnail) : [];
  const thumbSrc = thumbList[thumbIndex];
  return (
    <a
      className={`wpf-link-preview ${own ? 'own' : ''}`}
      href={url}
      target="_blank"
      rel="noreferrer noopener"
      title={preview.title}
    >
      {thumbSrc && (
        <span className="wpf-link-preview-thumb">
          <img
            src={thumbSrc}
            alt=""
            loading="lazy"
            onError={() => setThumbIndex((index) => index + 1)}
          />
        </span>
      )}
      <span className="wpf-link-preview-copy">
        <span className="wpf-link-preview-host">{preview.host}</span>
        <span className="wpf-link-preview-title">{preview.title}</span>
      </span>
    </a>
  );
}

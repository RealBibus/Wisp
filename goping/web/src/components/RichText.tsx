import { useEffect, useState } from 'react';
import { getStickerMap, stickerUrl, subscribeStickers } from '../stickers';

interface Props {
  text: string;
}

interface Segment {
  key: string;
  text: string;
  number?: number;
}

interface InlinePart {
  key: string;
  text: string;
  kind: 'text' | 'link' | 'mention';
  href?: string;
}

function escapeRegex(value: string): string {
  return value.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
}

/** URL: http/https до первого пробела; хвостовая пунктуация и незакрытые скобки не считаются частью ссылки. */
function trimUrlTail(raw: string): string {
  let url = raw;
  for (;;) {
    const last = url[url.length - 1];
    if (last === undefined) break;
    if (".,;:!?*'\"…".includes(last)) { url = url.slice(0, -1); continue; }
    if (last === ')' && !url.includes('(')) { url = url.slice(0, -1); continue; }
    if (last === ']' && !url.includes('[')) { url = url.slice(0, -1); continue; }
    if (last === '}' && !url.includes('{')) { url = url.slice(0, -1); continue; }
    break;
  }
  return url;
}

function splitInline(text: string, keyPrefix: string): InlinePart[] {
  const parts: InlinePart[] = [];
  let pattern: RegExp;
  try {
    pattern = /(https?:\/\/[^\s]+)|(@[\p{L}\p{N}_]+)/gu;
  } catch {
    return [{ key: `${keyPrefix}t`, text, kind: 'text' }];
  }
  let last = 0;
  let match: RegExpExecArray | null;
  while ((match = pattern.exec(text)) !== null) {
    if (match.index > last) {
      parts.push({ key: `${keyPrefix}t${last}`, text: text.slice(last, match.index), kind: 'text' });
    }
    if (match[1]) {
      const url = trimUrlTail(match[1]);
      parts.push({ key: `${keyPrefix}l${match.index}`, text: url, kind: 'link', href: url });
      const tail = match[1].slice(url.length);
      if (tail) parts.push({ key: `${keyPrefix}t${match.index}x`, text: tail, kind: 'text' });
    } else {
      parts.push({ key: `${keyPrefix}m${match.index}`, text: match[2], kind: 'mention' });
    }
    last = match.index + match[0].length;
  }
  if (last < text.length) parts.push({ key: `${keyPrefix}t${last}`, text: text.slice(last), kind: 'text' });
  return parts;
}

function tokenize(text: string): Segment[] {
  const mapped = [...getStickerMap().keys()].sort((a, b) => b.length - a.length);
  if (!text) return [];
  const source = [':emoji_(\\d+):', ...mapped.map(escapeRegex)].join('|');
  let pattern: RegExp;
  try {
    pattern = new RegExp(source, 'g');
  } catch {
    return [{ key: 'plain', text }];
  }

  const segments: Segment[] = [];
  let last = 0;
  let match: RegExpExecArray | null;
  while ((match = pattern.exec(text)) !== null) {
    if (match.index > last) segments.push({ key: `t${last}`, text: text.slice(last, match.index) });
    const raw = match[0];
    const number = match[1] ? Number(match[1]) : getStickerMap().get(raw);
    segments.push({ key: `e${match.index}`, text: raw, number });
    last = match.index + raw.length;
  }
  if (last < text.length) segments.push({ key: `t${last}`, text: text.slice(last) });
  return segments;
}

/** Текст сообщения с картинками из локального пака — как в desktop-клиенте. */
export function RichText({ text }: Props) {
  const [, setVersion] = useState(0);
  useEffect(() => subscribeStickers(() => setVersion((value) => value + 1)), []);

  return (
    <span className="plain-text">
      {tokenize(text).map((segment) => {
        const url = segment.number !== undefined ? stickerUrl(segment.number) : undefined;
        if (segment.number !== undefined && url) {
          return <img key={segment.key} className="inline-sticker" src={url} alt={segment.text} />;
        }
        return splitInline(segment.text, segment.key).map((part) => {
          if (part.kind === 'link') {
            return (
              <a key={part.key} className="rt-link" href={part.href} target="_blank" rel="noreferrer noopener">
                {part.text}
              </a>
            );
          }
          if (part.kind === 'mention') {
            return <span key={part.key} className="rt-mention">{part.text}</span>;
          }
          return <span key={part.key}>{part.text}</span>;
        });
      })}
    </span>
  );
}

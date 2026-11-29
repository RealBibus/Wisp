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

function escapeRegex(value: string): string {
  return value.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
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
        return <span key={segment.key}>{segment.text}</span>;
      })}
    </span>
  );
}

import { useEffect, useRef, useState } from 'react';
import { EMOJI_CATALOG, type EmojiItem } from '../../content/emojiCatalog';
import { MdiIcon } from './Icon';

interface StickerEntry {
  file: string;
  name: string;
}

interface Props {
  onPick: (emoji: string) => void;
  onPickSticker?: (file: string) => void;
  open: boolean;
  onOpenChange: (open: boolean) => void;
}

const MAX_VISIBLE = 160;
const STICKERS_MAX_VISIBLE = 300;

let stickerCatalogPromise: Promise<StickerEntry[]> | null = null;

function loadStickerCatalog(): Promise<StickerEntry[]> {
  stickerCatalogPromise ??= fetch('/stickers/catalog.json')
    .then((response) => (response.ok ? response.json() : []))
    .catch(() => [] as StickerEntry[]);
  return stickerCatalogPromise;
}

export function EmojiPicker({ onPick, onPickSticker, open, onOpenChange }: Props) {
  const [search, setSearch] = useState('');
  const [category, setCategory] = useState<string>(EMOJI_CATALOG[0]?.name ?? '');
  const [tab, setTab] = useState<'emoji' | 'stickers'>('emoji');
  const [stickers, setStickers] = useState<StickerEntry[]>([]);
  const holderRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (open && tab === 'stickers' && stickers.length === 0) {
      void loadStickerCatalog().then(setStickers);
    }
  }, [open, tab, stickers.length]);



  useEffect(() => {
    if (!open) return;
    const onDown = (event: MouseEvent) => {
      if (holderRef.current?.contains(event.target as Node)) return;
      onOpenChange(false);
    };
    window.addEventListener('mousedown', onDown);
    return () => window.removeEventListener('mousedown', onDown);
  }, [open, onOpenChange]);



  const query = search.trim().toLowerCase();
  const visible = tab === 'stickers'
    ? (query ? stickers.filter((s) => s.name.toLowerCase().includes(query)) : stickers).slice(0, STICKERS_MAX_VISIBLE)
    : query
      ? EMOJI_CATALOG
        .flatMap((cat) => cat.items)
        .filter((emoji) => emoji.name.toLowerCase().includes(query))
        .slice(0, MAX_VISIBLE)
      : (EMOJI_CATALOG.find((cat) => cat.name === category)?.items ?? []).slice(0, MAX_VISIBLE);

  const pick = (value: string) => {
    onPick(value);
    onOpenChange(false);
    setSearch('');
  };

  const pickSticker = (file: string) => {
    onPickSticker?.(file);
    onOpenChange(false);
    setSearch('');
  };

  return (
    <div className="emoji-holder" ref={holderRef}>
      <button className="wpf-composer-icon" title="Emoji" onClick={() => onOpenChange(!open)}>
        <MdiIcon name="emoticon" size={19} />
      </button>
      {open && (
        <div className="emoji-popover">
          <div className="emoji-head">
            <div className="emoji-tabs">
              <button className={`emoji-tab ${tab === 'emoji' ? 'selected' : ''}`} onClick={() => setTab('emoji')}>Emoji</button>
              {onPickSticker && (
                <button className={`emoji-tab ${tab === 'stickers' ? 'selected' : ''}`} onClick={() => setTab('stickers')}>Stickers</button>
              )}
            </div>
            <button className="wpf-composer-icon emoji-close" onClick={() => onOpenChange(false)}>
              <svg width="14" height="14" viewBox="0 0 14 14" aria-hidden="true">
                <path d="M2,2 L12,12 M12,2 L2,12" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round" />
              </svg>
            </button>
          </div>
          <input
            className="emoji-search"
            value={search}
            placeholder={tab === 'stickers' ? 'Search stickers' : 'Search emoji'}
            onChange={(event) => setSearch(event.target.value)}
          />
          {tab === 'emoji' && !search.trim() && (
            <div className="emoji-chips">
              {EMOJI_CATALOG.map((cat) => (
                <button
                  key={cat.name}
                  className={`emoji-chip ${category === cat.name ? 'selected' : ''}`}
                  title={cat.name}
                  onClick={() => { setCategory(cat.name); setSearch(''); }}
                >{cat.name}</button>
              ))}
            </div>
          )}
          {tab === 'emoji' ? (
            <div className="emoji-grid">
              {visible.filter((item): item is EmojiItem => 'char' in item).map((emoji, index) => (
                <button key={`${emoji.char}-${index}`} title={emoji.name} onClick={() => pick(emoji.char)}>{emoji.char}</button>
              ))}
            </div>
          ) : (
            <div className="emoji-grid sticker-grid">
              {(visible as StickerEntry[]).map((sticker) => (
                <button key={sticker.file} title={sticker.name} onClick={() => pickSticker(sticker.file)}>
                  <img src={`/stickers/${sticker.file}`} alt={sticker.name} loading="lazy" />
                </button>
              ))}
              {stickers.length === 0 && <div className="emoji-empty">No stickers</div>}
            </div>
          )}
        </div>
      )}
    </div>
  );
}

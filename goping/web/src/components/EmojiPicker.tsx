import { useEffect, useRef, useState } from 'react';
import { EMOJI_CATALOG } from '../emojiCatalog';
import { MdiIcon } from './Icon';

interface Props {
  onPick: (emoji: string) => void;
  open: boolean;
  onOpenChange: (open: boolean) => void;
}

const MAX_VISIBLE = 160;

export function EmojiPicker({ onPick, open, onOpenChange }: Props) {
  const [search, setSearch] = useState('');
  const [category, setCategory] = useState<string>(EMOJI_CATALOG[0]?.name ?? '');
  const holderRef = useRef<HTMLDivElement>(null);

  // Close when clicking anywhere outside the picker (attach menu excluded:
  // opening one popup closes the other at the App level).
  useEffect(() => {
    if (!open) return;
    const onDown = (event: MouseEvent) => {
      if (holderRef.current?.contains(event.target as Node)) return;
      onOpenChange(false);
    };
    window.addEventListener('mousedown', onDown);
    return () => window.removeEventListener('mousedown', onDown);
  }, [open, onOpenChange]);

  // Desktop parity: a query searches every emoji name across all categories,
  // otherwise the selected category is shown, capped like the desktop picker.
  const visible = search.trim()
    ? EMOJI_CATALOG
      .flatMap((cat) => cat.items)
      .filter((emoji) => emoji.name.toLowerCase().includes(search.trim().toLowerCase()))
      .slice(0, MAX_VISIBLE)
    : (EMOJI_CATALOG.find((cat) => cat.name === category)?.items ?? []).slice(0, MAX_VISIBLE);

  const pick = (value: string) => {
    onPick(value);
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
            <b>Emoji</b>
            <button className="wpf-composer-icon emoji-close" onClick={() => onOpenChange(false)}>
              <svg width="14" height="14" viewBox="0 0 14 14" aria-hidden="true">
                <path d="M2,2 L12,12 M12,2 L2,12" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round" />
              </svg>
            </button>
          </div>
          <input
            className="emoji-search"
            value={search}
            placeholder="Search emoji"
            onChange={(event) => setSearch(event.target.value)}
          />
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
          <div className="emoji-grid">
            {visible.map((emoji, index) => (
              <button key={`${emoji.char}-${index}`} title={emoji.name} onClick={() => pick(emoji.char)}>{emoji.char}</button>
            ))}
          </div>
        </div>
      )}
    </div>
  );
}

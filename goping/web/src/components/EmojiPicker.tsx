import { useEffect, useRef, useState } from 'react';
import type { InputHTMLAttributes } from 'react';
import { clearStickers, importStickerFolder, listStickers, subscribeStickers } from '../stickers';
import type { Sticker } from '../stickers';

interface Props {
  onPick: (emoji: string) => void;
}

const EMOJI_CATEGORIES = ['Smileys', 'People', 'Animals', 'Food', 'Travel', 'Nature', 'Objects', 'Symbols', 'Flags'] as const;

const EMOJI_BY_CATEGORY: Record<string, string[]> = {
  Smileys: ['😀', '😃', '😄', '😁', '😂', '🙂', '😉', '😍', '😎', '🥳', '😭', '😴'],
  People: ['👍', '👎', '👏', '🙌', '🤝', '💪', '🙏', '✌️', '🤞', '👋', '🧠', '👀'],
  Animals: ['🐶', '🐱', '🐭', '🐹', '🐰', '🦊', '🐻', '🐼', '🐸', '🐵', '🦄', '🐝'],
  Food: ['🍎', '🍊', '🍋', '🍉', '🍇', '🍕', '🍔', '🍟', '🌮', '🍜', '☕', '🍰'],
  Travel: ['🚗', '🚕', '🚌', '🚲', '✈️', '🚀', '🚁', '⛵', '🏠', '🏖️', '🗺️', '🧭'],
  Nature: ['🌈', '☀️', '🌙', '⭐', '🔥', '💧', '🌊', '🌲', '🌸', '🍀', '🌻', '❄️'],
  Objects: ['💡', '📱', '💻', '⌨️', '🖨️', '📷', '🎵', '📚', '✏️', '📌', '🔒', '🔑'],
  Symbols: ['❤️', '💙', '✅', '❌', '⚡', '✨', '🎉', '💯', '🔔', '♻️', '⚠️', '⛔'],
  Flags: ['🏳️', '🏴', '🏁', '🚩', '🇷🇺', '🇺🇸', '🇬🇧', '🇩🇪', '🇫🇷', '🇨🇳', '🇯🇵', '🇰🇷'],
};

const folderProps = { webkitdirectory: '', directory: '' } as unknown as InputHTMLAttributes<HTMLInputElement>;

export function EmojiPicker({ onPick }: Props) {
  const [open, setOpen] = useState(false);
  const [tab, setTab] = useState<'pack' | 'unicode'>('pack');
  const [stickers, setStickers] = useState<Sticker[]>([]);
  const [status, setStatus] = useState('');
  const [page, setPage] = useState(0);
  const [category, setCategory] = useState<string>(EMOJI_CATEGORIES[0]);
  const folderRef = useRef<HTMLInputElement>(null);
  const filesRef = useRef<HTMLInputElement>(null);

  useEffect(() => {
    let active = true;
    const load = () => {
      void listStickers().then((items) => { if (active) setStickers(items); });
    };
    load();
    const unsubscribe = subscribeStickers(load);
    return () => { active = false; unsubscribe(); };
  }, []);

  const pick = (value: string) => {
    onPick(value);
    setOpen(false);
  };

  const importPack = async (files: FileList | null) => {
    if (!files || files.length === 0) return;
    setStatus('Importing pack…');
    try {
      const count = await importStickerFolder(files);
      setStatus(count ? `Imported ${count} stickers.` : 'No emojiP/image N.svg files found.');
      setTab('pack');
    } catch (error) {
      setStatus('Import failed: ' + String(error));
    }
  };

  const perPage = 48;
  const pages = Math.max(1, Math.ceil(stickers.length / perPage));
  const visibleStickers = stickers.slice(page * perPage, (page + 1) * perPage);

  return (
    <div className="emoji-holder">
      <button className="wpf-composer-icon" title="Emoji" onClick={() => setOpen((value) => !value)}>
        <svg width="18" height="18" viewBox="0 0 24 24" aria-hidden="true">
          <ellipse cx="12" cy="12" rx="10" ry="10" fill="none" stroke="currentColor" strokeWidth="1.8" />
          <ellipse cx="8" cy="9.5" rx="1" ry="1" fill="currentColor" />
          <ellipse cx="16" cy="9.5" rx="1" ry="1" fill="currentColor" />
          <path d="M7,14 Q12,19 17,14" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" />
        </svg>
      </button>
      {open && (
        <div className="emoji-popover">
          <div className="emoji-tabs">
            <button className={`wpf-filter ${tab === 'pack' ? 'selected' : ''}`} onClick={() => setTab('pack')}>Pack</button>
            <button className={`wpf-filter ${tab === 'unicode' ? 'selected' : ''}`} onClick={() => setTab('unicode')}>Unicode</button>
          </div>

          {tab === 'pack' ? (
            <>
              {stickers.length === 0 && (
                <div className="sticker-empty">Emoji pack is not installed (emojiP folder is missing).</div>
              )}
              <div className="emoji-grid sticker-grid">
                {visibleStickers.map((sticker) => (
                  <button
                    key={sticker.number}
                    title={`:emoji_${sticker.number}:`}
                    onClick={() => pick(`:emoji_${sticker.number}:`)}
                  >
                    <img src={sticker.url} alt="" />
                  </button>
                ))}
              </div>
              <div className="pack-pager">
                <button onClick={() => setPage((value) => Math.max(0, value - 1))}>‹</button>
                <span>{page + 1} / {pages}</span>
                <button onClick={() => setPage((value) => Math.min(pages - 1, value + 1))}>›</button>
              </div>
              <input
                ref={folderRef}
                type="file"
                multiple
                hidden
                {...folderProps}
                onChange={(event) => {
                  void importPack(event.target.files);
                  event.target.value = '';
                }}
              />
              <input
                ref={filesRef}
                type="file"
                multiple
                accept=".svg,.txt"
                hidden
                onChange={(event) => {
                  void importPack(event.target.files);
                  event.target.value = '';
                }}
              />
              <div className="sticker-actions">
                <button className="wpf-ghost" onClick={() => folderRef.current?.click()}>Import folder</button>
                <button className="wpf-ghost" onClick={() => filesRef.current?.click()}>Select files</button>
                {stickers.length > 0 && (
                  <button className="wpf-ghost" onClick={() => void clearStickers().then(() => setStatus('Pack removed.'))}>Remove</button>
                )}
              </div>
              {status && <div className="sticker-status">{status}</div>}
            </>
          ) : (
            <>
              <div className="unicode-category-bar">
                {EMOJI_CATEGORIES.map((item) => (
                  <button key={item} className={`wpf-filter ${category === item ? 'selected' : ''}`} onClick={() => setCategory(item)}>
                    {item}
                  </button>
                ))}
              </div>
              <div className="emoji-grid unicode-grid">
                {(EMOJI_BY_CATEGORY[category] || []).map((emoji) => (
                  <button key={emoji} title="Insert emoji" onClick={() => pick(emoji)}>{emoji}</button>
                ))}
              </div>
            </>
          )}
        </div>
      )}
    </div>
  );
}

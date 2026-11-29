import { useEffect, useRef, useState } from 'react';
import type { InputHTMLAttributes } from 'react';
import { clearStickers, importStickerFolder, listStickers, subscribeStickers } from '../stickers';
import type { Sticker } from '../stickers';
import { Icon } from './Icon';

interface Props {
  onPick: (emoji: string) => void;
}

const EMOJI = [
  '😀', '😄', '😂', '🙂', '😉', '😍', '🤔', '😎', '🥳', '😭',
  '👍', '👎', '👏', '🙌', '🤝', '💪', '🙏', '✌️', '❤️', '💙',
  '🔥', '✨', '🎉', '💡', '✅', '❌', '⚡', '🌈', '☕', '🍕',
];

const folderProps = { webkitdirectory: '', directory: '' } as unknown as InputHTMLAttributes<HTMLInputElement>;

export function EmojiPicker({ onPick }: Props) {
  const [open, setOpen] = useState(false);
  const [tab, setTab] = useState<'pack' | 'unicode'>('pack');
  const [stickers, setStickers] = useState<Sticker[]>([]);
  const [status, setStatus] = useState('');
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

  return (
    <div className="emoji-holder">
      <button className="composer-tool" title="Emoji and my sticker pack" onClick={() => setOpen((value) => !value)}>
        <Icon name="smile" size={19} />
      </button>
      {open && (
        <div className="emoji-popover">
          <div className="emoji-tabs">
            <button className={tab === 'pack' ? 'active' : ''} onClick={() => setTab('pack')}>My pack</button>
            <button className={tab === 'unicode' ? 'active' : ''} onClick={() => setTab('unicode')}>Unicode</button>
          </div>

          {tab === 'unicode' ? (
            <div className="emoji-grid">
              {EMOJI.map((emoji) => (
                <button key={emoji} title="Insert emoji" onClick={() => pick(emoji)}>{emoji}</button>
              ))}
            </div>
          ) : (
            <div className="sticker-pack">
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
              {stickers.length > 0 ? (
                <div className="emoji-grid sticker-grid">
                  {stickers.map((sticker) => (
                    <button
                      key={sticker.number}
                      title={`:emoji_${sticker.number}:`}
                      onClick={() => pick(`:emoji_${sticker.number}:`)}
                    >
                      <img src={sticker.url} alt="" />
                    </button>
                  ))}
                </div>
              ) : (
                <div className="sticker-empty">
                  No pack imported yet. Choose the desktop <code>emojiP</code> folder to use your stickers here.
                </div>
              )}
              <div className="sticker-actions">
                <button onClick={() => folderRef.current?.click()}>Import folder</button>
                <button onClick={() => filesRef.current?.click()}>Select files</button>
                {stickers.length > 0 && (
                  <button onClick={() => void clearStickers().then(() => setStatus('Pack removed.'))}>Remove</button>
                )}
              </div>
              {status && <div className="sticker-status">{status}</div>}
            </div>
          )}
        </div>
      )}
    </div>
  );
}

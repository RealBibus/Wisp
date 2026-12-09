import { useEffect, useRef, useState } from 'react';

const POOL = 'abcdefghijklmnopqrstuvwxyz0123456789#%&@$*';

/** Decode-style text animation: the target resolves left to right out of
 * random characters, like a spinner of letters. Replays on every text change. */
export function ScrambleText({ text, className }: { text: string; className?: string }) {
  const [display, setDisplay] = useState(text);
  const previous = useRef(text);

  useEffect(() => {
    const from = previous.current;
    previous.current = text;
    const total = Math.max(text.length, 14);
    const totalFrames = total + 8;
    let frame = 0;

    const tick = () => {
      frame++;
      const progress = frame / totalFrames;
      const revealed = Math.floor(text.length * progress);
      let out = '';
      for (let i = 0; i < text.length; i++) {
        if (i < revealed || text[i] === ' ') out += text[i];
        else out += POOL[Math.floor(Math.random() * POOL.length)];
      }
      setDisplay(out);
      if (frame >= totalFrames) {
        setDisplay(text);
        window.clearInterval(id);
      }
    };
    const id = window.setInterval(tick, 28);
    return () => window.clearInterval(id);
  }, [text]);

  return <span className={className}>{display}</span>;
}

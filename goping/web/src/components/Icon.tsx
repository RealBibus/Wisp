import type { CSSProperties } from 'react';

export type IconName = keyof typeof glyphs;

interface Props {
  name: IconName;
  size?: number;
  className?: string;
  strokeWidth?: number;
}

const glyphs = {
  logo: '\uE8BD',
  search: '\uE721',
  user: '\uE77B',
  shield: '\uE83F',
  server: '\uE896',
  refresh: '\uE72C',
  phone: '\uE717',
  phoneOff: '\uE717',
  video: '\uE714',
  mic: '\uE720',
  micOff: '\uE720',
  volume: '\uE767',
  volumeOff: '\uE767',
  screen: '\uEBC6',
  paperclip: '\uE898',
  send: '\uE8CA',
  poll: '\uE90A',
  smile: '\uE763',
  pin: '\uE718',
  reply: '\uE8CA',
  copy: '\uE8C8',
  edit: '\uE70F',
  forward: '\uE72A',
  trash: '\uE74D',
  close: '\uE8BB',
  check: '\uE73E',
  plus: '\uE710',
  play: '\u25B6',
  pause: '\u2759\u2759',
  image: '\uE91B',
  file: '\uE8E5',
  download: '\uE896',
  logout: '\uE7E8',
  save: '\uE74E',
  alert: '\uE783',
  clock: '\uE823',
  message: '\uE8BD',
  chevronDown: '\uE70D',
  arrowDown: '\uE74B',
  more: '\uE712',
  moon: '\uE708',
  sun: '\uE706',
} as const;

function decodeGlyph(code: string): string {
  // JSX string attributes keep "\uXXXX" as literal text, so decode it here.
  return code.replace(/\\u([0-9A-Fa-f]{4})/g, (_, hex: string) =>
    String.fromCharCode(parseInt(hex, 16)),
  );
}

export function Glyph({
  code,
  size = 14,
  className = '',
  style,
  title,
}: {
  code: string;
  size?: number;
  className?: string;
  style?: CSSProperties;
  title?: string;
}) {
  return (
    <span
      className={`glyph ${className}`}
      style={{ fontSize: `${size}px`, ...style }}
      title={title}
      aria-hidden="true"
    >
      {decodeGlyph(code)}
    </span>
  );
}

export function Icon({ name, size = 14, className, strokeWidth: _strokeWidth }: Props) {
  return <Glyph code={glyphs[name]} size={size} className={className} />;
}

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

/** Material Design outline paths — the same icon set the Avalonia client draws
 *  in the chat-list preview (ImageOutline / VideoOutline / FileOutline). */
const mdiPaths = {
  image: 'M19,19H5V5H19M19,3H5A2,2 0 0,0 3,5V19A2,2 0 0,0 5,21H19A2,2 0 0,0 21,19V5A2,2 0 0,0 19,3M13.96,12.29L11.21,15.83L9.25,13.47L6.5,17H17.5L13.96,12.29Z',
  video: 'M15,8V16H5V8H15M16,6H4A1,1 0 0,0 3,7V17A1,1 0 0,0 4,18H16A1,1 0 0,0 17,17V13.5L21,17.5V6.5L17,10.5V7A1,1 0 0,0 16,6Z',
  file: 'M14,2H6A2,2 0 0,0 4,4V20A2,2 0 0,0 6,22H18A2,2 0 0,0 20,20V8L14,2M18,20H6V4H13V9H18V20Z',
  paperclip: 'M16.5,6V17.5A4,4 0 0,1 12.5,21.5A4,4 0 0,1 8.5,17.5V5A2.5,2.5 0 0,1 11,2.5A2.5,2.5 0 0,1 13.5,5V15.5A1,1 0 0,1 12.5,16.5A1,1 0 0,1 11.5,15.5V6H10V15.5A2.5,2.5 0 0,0 12.5,18A2.5,2.5 0 0,0 15,15.5V5A4,4 0 0,0 11,1A4,4 0 0,0 7,5V17.5A5.5,5.5 0 0,0 12.5,23A5.5,5.5 0 0,0 18,17.5V6H16.5Z',
  emoticon: 'M12,2A10,10 0 0,0 2,12A10,10 0 0,0 12,22A10,10 0 0,0 22,12A10,10 0 0,0 12,2M12,20A8,8 0 0,1 4,12A8,8 0 0,1 12,4A8,8 0 0,1 20,12A8,8 0 0,1 12,20M9,9.5C9,10.3 8.3,11 7.5,11C6.7,11 6,10.3 6,9.5C6,8.7 6.7,8 7.5,8C8.3,8 9,8.7 9,9.5M18,9.5C18,10.3 17.3,11 16.5,11C15.7,11 15,10.3 15,9.5C15,8.7 15.7,8 16.5,8C17.3,8 18,8.7 18,9.5M7.85,15.15C8.45,16.3 10.15,17.5 12,17.5C13.85,17.5 15.55,16.3 16.15,15.15L17.6,15.95C16.6,17.65 14.4,19 12,19C9.6,19 7.4,17.65 6.4,15.95L7.85,15.15Z',
  fileDocument: 'M14,2H6A2,2 0 0,0 4,4V20A2,2 0 0,0 6,22H18A2,2 0 0,0 20,20V8L14,2M18,20H6V4H13V9H18V20M8.93,12.22H16V19H8.93V12.22M16,14.22H14.33V13.22H16V14.22M16,16.22H14.33V15.22H16V16.22M16,18.22H14.33V17.22H16V18.22M13.33,18.22H9.93V17.22H13.33V18.22M13.33,16.22H9.93V15.22H13.33V16.22M13.33,14.22H9.93V13.22H13.33V14.22Z',
  poll: 'M5,9.2H7V19H5V9.2M10.6,5H12.6V19H10.6V5M16.2,13H18.2V19H16.2V13M22,21H2V3H22V21M20,5H4V19H20V5Z',
  send: 'M2,21L23,12L2,3V10L17,12L2,14V21Z',
} as const;

export type MdiName = keyof typeof mdiPaths;

export function MdiIcon({ name, size = 13, className }: { name: MdiName; size?: number; className?: string }) {
  return (
    <svg
      viewBox="0 0 24 24"
      width={size}
      height={size}
      className={className}
      style={{ verticalAlign: '-2px' }}
      aria-hidden="true"
    >
      <path fill="currentColor" d={mdiPaths[name]} />
    </svg>
  );
}

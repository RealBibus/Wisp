import type { ReactNode } from 'react';

export type IconName = keyof typeof icons;

interface Props {
  name: IconName;
  size?: number;
  className?: string;
  strokeWidth?: number;
}

const icons = {
  logo: <>
    <circle cx="12" cy="12" r="8.5" />
    <circle cx="12" cy="12" r="3" fill="currentColor" stroke="none" />
    <path d="M12 1.5v2.5M12 20v2.5M1.5 12H4M20 12h2.5" />
  </>,
  search: <><circle cx="10.5" cy="10.5" r="6.5" /><path d="m20 20-4-4" /></>,
  user: <><circle cx="12" cy="8" r="4" /><path d="M4.5 21a7.5 7.5 0 0 1 15 0" /></>,
  shield: <><path d="M12 2.5 5 5.5v6c0 4.5 2.8 7.9 7 9.5 4.2-1.6 7-5 7-9.5v-6z" /><path d="m9 12 2 2 4-4" /></>,
  server: <><rect x="3" y="4" width="18" height="6.5" rx="2" /><rect x="3" y="13.5" width="18" height="6.5" rx="2" /><path d="M7 7.2h.01M7 16.8h.01" /></>,
  refresh: <><path d="M20 11a8 8 0 1 0-2.3 6" /><path d="M20 4v7h-7" /></>,
  phone: <path d="M21.5 16.8v2.7a2 2 0 0 1-2.2 2 19 19 0 0 1-8.3-3 19 19 0 0 1-5.9-5.9 19 19 0 0 1-3-8.4 2 2 0 0 1 2-2.2h2.7a2 2 0 0 1 2 1.7c.1.9.3 1.8.6 2.6a2 2 0 0 1-.4 2.1L7.7 9a15 15 0 0 0 5.8 5.8l1.1-1.1a2 2 0 0 1 2.1-.4c.8.3 1.7.5 2.6.6a2 2 0 0 1 2.2 1.9z" />,
  phoneOff: <><path d="M21.5 16.8v2.7a2 2 0 0 1-2.2 2 19 19 0 0 1-8.3-3 19 19 0 0 1-5.9-5.9 19 19 0 0 1-3-8.4 2 2 0 0 1 2-2.2h2.7" /><path d="M3 3l18 18" /></>,
  video: <><rect x="2.5" y="6" width="13" height="12" rx="2.5" /><path d="m21.5 8.5-6 3.5 6 3.5z" /></>,
  mic: <><rect x="9" y="3" width="6" height="11" rx="3" /><path d="M5 11a7 7 0 0 0 14 0M12 18v3M9 21h6" /></>,
  micOff: <><path d="M9 9v2a3 3 0 0 0 5 2.2M15 11V6a3 3 0 0 0-5.8-1.1" /><path d="M5 11a7 7 0 0 0 11.5 5.4M19 11a7 7 0 0 1-.3 2M12 18v3M9 21h6M3 3l18 18" /></>,
  volume: <><path d="M4 9v6h4l5 4V5L8 9z" /><path d="M16.5 8.5a5 5 0 0 1 0 7M19 6a8.5 8.5 0 0 1 0 12" /></>,
  volumeOff: <><path d="M4 9v6h4l5 4V5L8 9z" /><path d="m17 9 5 6M22 9l-5 6" /></>,
  screen: <><rect x="2.5" y="4" width="19" height="13" rx="2" /><path d="M8 21h8M12 17v4" /></>,
  paperclip: <path d="M20.5 11.5 12 20a5 5 0 0 1-7-7l8.5-8.5a3.5 3.5 0 0 1 5 5L10 17.5a2 2 0 0 1-3-3L14.5 7" />,
  send: <><path d="m21.5 2.5-7 19-4-8.5-8.5-4z" /><path d="M21.5 2.5 10.5 13" /></>,
  poll: <><rect x="3" y="12" width="4" height="8" rx="1" /><rect x="10" y="5" width="4" height="15" rx="1" /><rect x="17" y="9" width="4" height="11" rx="1" /></>,
  smile: <><circle cx="12" cy="12" r="9" /><path d="M8 14.5s1.4 2 4 2 4-2 4-2" /><path d="M9 9.5h.01M15 9.5h.01" /></>,
  pin: <><path d="M12 15v6M9 3h6l-1 6 3 3v2H7v-2l3-3z" /></>,
  reply: <><path d="m9 17-5-5 5-5" /><path d="M4 12h9a7 7 0 0 1 7 7v1" /></>,
  copy: <><rect x="8" y="8" width="12" height="12" rx="2" /><path d="M16 8V6a2 2 0 0 0-2-2H6a2 2 0 0 0-2 2v8a2 2 0 0 0 2 2h2" /></>,
  edit: <><path d="m4 20 4.5-1L20 7.5a2.8 2.8 0 0 0-4-4L4.5 15z" /><path d="m14.5 5.5 4 4" /></>,
  forward: <><path d="m15 17 5-5-5-5" /><path d="M20 12h-9a7 7 0 0 0-7 7v1" /></>,
  trash: <><path d="M4 7h16M9 7V4h6v3M6.5 7l1 13.5h9L17.5 7M10 11v6M14 11v6" /></>,
  close: <path d="M18 6 6 18M6 6l12 12" />,
  check: <path d="m5 12.5 4.5 4.5L19 7" />,
  plus: <path d="M12 5v14M5 12h14" />,
  play: <path d="m8 5 11 7-11 7z" />,
  pause: <path d="M9 5v14M15 5v14" />,
  image: <><rect x="3" y="4" width="18" height="16" rx="2" /><circle cx="8.5" cy="9" r="1.8" /><path d="m21 16-5.5-5.5L5 20" /></>,
  file: <><path d="M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8z" /><path d="M14 3v5h5" /></>,
  download: <><path d="M12 3v12m0 0 4-4m-4 4-4-4M4 17v3h16v-3" /></>,
  logout: <><path d="M10 16.5 15 12l-5-4.5M15 12H3M21 19V5a2 2 0 0 0-2-2h-5" /></>,
  save: <><path d="M5 3h11l3 3v15H5z" /><path d="M8 3v6h8V3M8 21v-7h8v7" /></>,
  volumeIcon: <><path d="M4 9v6h4l5 4V5L8 9z" /></>,
  alert: <><path d="M12 3 2.5 20h19z" /><path d="M12 9v5M12 17h.01" /></>,
  clock: <><circle cx="12" cy="12" r="9" /><path d="M12 7v5l3 2" /></>,
  message: <path d="M21 11.5a8 8 0 0 1-8 8H7.5L3 22l1.5-5A8 8 0 1 1 21 11.5z" />,
  chevronDown: <path d="m6 9 6 6 6-6" />,
  arrowDown: <><path d="M12 4v16m0 0 6-6m-6 6-6-6" /></>,
  more: <><circle cx="5" cy="12" r="1.4" fill="currentColor" stroke="none" /><circle cx="12" cy="12" r="1.4" fill="currentColor" stroke="none" /><circle cx="19" cy="12" r="1.4" fill="currentColor" stroke="none" /></>,
  moon: <path d="M20 14.5A8.5 8.5 0 0 1 9.5 4 8.5 8.5 0 1 0 20 14.5z" />,
  sun: <><circle cx="12" cy="12" r="4" /><path d="M12 2v2M12 20v2M2 12h2M20 12h2M4.9 4.9l1.4 1.4M17.7 17.7l1.4 1.4M19.1 4.9l-1.4 1.4M6.3 17.7l-1.4 1.4" /></>,
} satisfies Record<string, ReactNode>;

export function Icon({ name, size = 18, className, strokeWidth = 1.7 }: Props) {
  return (
    <svg
      className={className}
      width={size}
      height={size}
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      strokeWidth={strokeWidth}
      strokeLinecap="round"
      strokeLinejoin="round"
      aria-hidden="true"
      focusable="false"
    >
      {icons[name]}
    </svg>
  );
}

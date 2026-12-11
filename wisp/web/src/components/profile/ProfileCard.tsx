import { useEffect, useState } from 'react';
import type { ApiClient } from '../../api/api';
import type { UserDto } from '../../types';
import { useCachedUrl } from '../../media/mediaCache';

interface Props {
  api: ApiClient;
  user: UserDto;
  onUser: (user: UserDto) => void;
  onEditProfile: () => void;
  onCopyId: () => void;
  onLogout: () => void;
  onClose: () => void;
}

const STATUS_COLORS: Record<string, string> = {
  online: '#3DD68C',
  idle: '#F0B232',
  dnd: '#F23F43',
  invisible: '#80848E',
};

const STATUS_LABELS: Record<string, string> = {
  online: 'Online',
  idle: 'Idle',
  dnd: 'Do Not Disturb',
  invisible: 'Invisible',
};

const DURATIONS: Array<{ label: string; minutes: number | null }> = [
  { label: 'For 30 minutes', minutes: 30 },
  { label: 'For 1 hour', minutes: 60 },
  { label: 'For 4 hours', minutes: 240 },
  { label: 'For 8 hours', minutes: 480 },
  { label: 'For 24 hours', minutes: 1440 },
  { label: 'Until I turn it back', minutes: null },
];


function heroTimeImage(): string {
  const hour = new Date().getHours();
  if (hour >= 5 && hour < 11) return '/backgrounds/hero/hero-morning.png';
  if (hour >= 11 && hour < 17) return '/backgrounds/hero/hero-day.png';
  if (hour >= 17 && hour < 22) return '/backgrounds/hero/hero-evening.png';
  return '/backgrounds/hero/hero-night.png';
}

function isVideoUrl(url: string): boolean {
  const clean = url.split('?')[0].split('#')[0].toLowerCase();
  return clean.endsWith('.mp4') || clean.endsWith('.webm') || clean.endsWith('.mov') || clean.endsWith('.mkv');
}

export function ProfileCard({ api, user, onUser, onEditProfile, onCopyId, onLogout, onClose }: Props) {
  const [statusMenuOpen, setStatusMenuOpen] = useState(false);
  const [expanded, setExpanded] = useState<string | null>(null);

  const myStatus = (() => {
    const status = user.status || 'online';
    const until = user.statusUntil ? new Date(user.statusUntil) : null;
    return until && until.getTime() <= Date.now() ? 'online' : status;
  })();
  const statusColor = STATUS_COLORS[myStatus] || STATUS_COLORS.online;
  const statusLabel = STATUS_LABELS[myStatus] || 'Online';
  const bannerRawUrl = user.bannerUrl ? api.mediaUrl(user.bannerUrl) : '';
  const bannerUrl = useCachedUrl(bannerRawUrl);
  const bannerIsVideo = bannerUrl.length > 0 && isVideoUrl(bannerRawUrl);
  const avatarCachedUrl = useCachedUrl(user.avatarDisplayUrl || user.avatarUrl
    ? api.mediaUrl(user.avatarDisplayUrl || user.avatarUrl!)
    : '');


  useEffect(() => {
    const onDown = (event: MouseEvent) => {
      const target = event.target as HTMLElement;
      if (target.closest('.wpf-profile-card') || target.closest('.wpf-title-avatar')) return;
      onClose();
    };
    window.addEventListener('mousedown', onDown);
    return () => window.removeEventListener('mousedown', onDown);
  }, [onClose]);

  const applyStatus = async (status: string, minutes: number | null) => {
    setStatusMenuOpen(false);
    setExpanded(null);
    try {
      await api.setStatus(status, minutes);
    } catch {

    }
    const until = minutes ? new Date(Date.now() + minutes * 60_000).toISOString() : null;
    onUser({ ...user, status, statusUntil: until });
  };

  return (
    <div className="wpf-profile-card">
      <div className="wpc-hero" style={bannerUrl ? undefined : { backgroundImage: `url(${heroTimeImage()})` }}>
        {bannerUrl && (bannerIsVideo
          ? <video className="wpc-hero-media" src={bannerUrl} autoPlay muted loop playsInline />
          : <img className="wpc-hero-media" src={bannerUrl} alt="" />)}
      </div>
      <div className="wpc-body">
        <div className="wpc-avatar-row">
          <span className="wpc-avatar">
            {user.avatarDisplayUrl || user.avatarUrl
              ? <img src={avatarCachedUrl} alt="" />
              : <span className="wpc-avatar-initial">{((user.nickname || user.username || '?')[0] || '?').toUpperCase()}</span>}
            <i className="wpc-status-dot" style={{ background: statusColor }} title={statusLabel} />
          </span>
        </div>
        <div className="wpc-names">
          <b>{user.nickname || user.username}</b>
          <small>{user.username}</small>
        </div>
        {user.bio && <div className="wpc-bio">{user.bio}</div>}
      </div>

      <div className="wpc-rows">
        {!statusMenuOpen ? (
          <>
            <button className="wpc-row" onClick={() => setStatusMenuOpen(true)}>
              <span className="wpc-chip"><i className="wpc-dot" style={{ background: statusColor }} /></span>
              {statusLabel}
              <span className="wpc-chevron">›</span>
            </button>
            <button className="wpc-row" onClick={onEditProfile}>
              <span className="wpc-chip accent"><GlyphPencil /></span>
              Edit profile
            </button>
            <button className="wpc-row" onClick={onCopyId} title={user.id}>
              <span className="wpc-chip"><GlyphCopy /></span>
              Copy ID
            </button>
            <span className="wpc-sep" />
            <button className="wpc-row danger" onClick={onLogout}>
              <span className="wpc-chip danger"><GlyphLogout /></span>
              Log out
            </button>
          </>
        ) : (
          <>
            <button className="wpc-row" onClick={() => setStatusMenuOpen(false)}>
              <span className="wpc-chip"><span className="wpc-back">‹</span></span>
              <b>Status</b>
            </button>
            <button className="wpc-row" onClick={() => void applyStatus('online', null)}>
              <span className="wpc-chip"><i className="wpc-dot" style={{ background: STATUS_COLORS.online }} /></span>
              Online
            </button>
            {(['idle', 'dnd', 'invisible'] as const).map((key) => (
              <div key={key}>
                <button className="wpc-row" onClick={() => setExpanded(expanded === key ? null : key)}>
                  <span className="wpc-chip"><i className="wpc-dot" style={{ background: STATUS_COLORS[key] }} /></span>
                  {STATUS_LABELS[key]}
                  <span className="wpc-chevron">›</span>
                </button>
                {expanded === key && (
                  <div className="wpc-durations">
                    {DURATIONS.map((duration) => (
                      <button key={duration.label} className="wpc-row duration"
                              onClick={() => void applyStatus(key, duration.minutes)}>
                        {duration.label}
                      </button>
                    ))}
                  </div>
                )}
              </div>
            ))}
            <small className="wpc-note">You won't appear online to others while Invisible is on.</small>
          </>
        )}
      </div>
    </div>
  );
}

function GlyphPencil() {
  return (
    <svg viewBox="0 0 24 24" width="13" height="13" aria-hidden="true">
      <path fill="currentColor" d="M3 17.2V21h3.8L17.9 9.9l-3.8-3.8L3 17.2zM20.7 7.1a1 1 0 0 0 0-1.4l-2.4-2.4a1 1 0 0 0-1.4 0l-1.8 1.8 3.8 3.8 1.8-1.8z" />
    </svg>
  );
}

function GlyphCopy() {
  return (
    <svg viewBox="0 0 24 24" width="13" height="13" aria-hidden="true">
      <path fill="currentColor" d="M16 1H4a2 2 0 0 0-2 2v14h2V3h12V1zm3 4H8a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h11a2 2 0 0 0 2-2V7a2 2 0 0 0-2-2zm0 16H8V7h11v14z" />
    </svg>
  );
}

function GlyphLogout() {
  return (
    <svg viewBox="0 0 24 24" width="13" height="13" aria-hidden="true">
      <path fill="currentColor" d="M10 17v-2H5v-2h5v-2l3 3-3 3zm1-14a2 2 0 0 0-2 2v3h2V5h9v14h-9v-3H9v3a2 2 0 0 0 2 2h9a2 2 0 0 0 2-2V5a2 2 0 0 0-2-2h-9z" />
    </svg>
  );
}

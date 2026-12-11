import { useState } from 'react';
import type { ApiClient } from '../../api/api';
import type { UserDto } from '../../types';
import { useCachedUrl } from '../../media/mediaCache';

interface Props {
  api: ApiClient;
  user: UserDto;
  onUser: (user: UserDto) => void;
  onLogout: () => void;
  onClose: () => void;
}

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

export function ProfilePanel({ api, user, onUser, onLogout, onClose }: Props) {
  const [nickname, setNickname] = useState(user.nickname || '');
  const [username, setUsername] = useState(user.username || '');
  const [bio, setBio] = useState(user.bio || '');
  const [status, setStatus] = useState('');
  const [busy, setBusy] = useState(false);

  const avatarUrl = useCachedUrl(user.avatarDisplayUrl || user.avatarUrl
    ? api.mediaUrl(user.avatarDisplayUrl || user.avatarUrl!)
    : '');
  const bannerRawUrl = user.bannerUrl ? api.mediaUrl(user.bannerUrl) : '';
  const bannerUrl = useCachedUrl(bannerRawUrl);
  const bannerIsVideo = bannerUrl.length > 0 && isVideoUrl(bannerRawUrl);

  const save = async () => {
    setBusy(true);
    setStatus('');
    try {
      const response = await api.updateProfile({ nickname, username, bio });
      onUser(response.user);
      setStatus('Saved.');
    } catch (e) {
      setStatus(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  };

  const uploadAvatar = async (file: File) => {
    setBusy(true);
    setStatus('');
    try {
      const response = await api.updateAvatar(file);
      onUser(response.user);
      setStatus('Avatar updated.');
    } catch (e) {
      setStatus(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  };

  const removeAvatar = async () => {
    setBusy(true);
    setStatus('');
    try {
      const response = await api.deleteAvatar();
      onUser(response.user);
      setStatus('Avatar removed.');
    } catch (e) {
      setStatus(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  };

  const uploadBanner = async (file: File) => {
    setBusy(true);
    setStatus('');
    try {
      const response = await api.updateBanner(file);
      onUser(response.user);
      setStatus('Banner updated.');
    } catch (e) {
      setStatus(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  };

  const removeBanner = async () => {
    setBusy(true);
    setStatus('');
    try {
      const response = await api.deleteBanner();
      onUser(response.user);
      setStatus('Banner removed.');
    } catch (e) {
      setStatus(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="wpf-panel profile-panel">
      <div className="profile-scroll">
        <div className="profile-editor">
          <div className="profile-banner">
            {bannerUrl ? (bannerIsVideo
              ? <video className="profile-banner-media" src={bannerUrl} autoPlay muted loop playsInline />
              : <img className="profile-banner-media" src={bannerUrl} alt="" />)
              : <div className="profile-banner-fallback" style={{ backgroundImage: `url(${heroTimeImage()})` }} />}

            <div className="profile-banner-actions">
              <label className="profile-banner-button">
                Change banner
                <input type="file" accept="image/png,image/jpeg,image/gif,video/mp4,video/webm" hidden onChange={(e) => {
                  const file = e.target.files?.[0];
                  e.target.value = '';
                  if (file) void uploadBanner(file);
                }} />
              </label>
              {user.bannerUrl && (
                <button className="profile-banner-button danger" disabled={busy} onClick={() => void removeBanner()}>
                  Remove
                </button>
              )}
            </div>

            <button className="profile-close" onClick={onClose} aria-label="Close">×</button>
          </div>

          <div className="profile-avatar-row profile-avatar-overlap">
            <span className="profile-avatar">
              {avatarUrl
                ? <img src={avatarUrl} alt="" />
                : (user.nickname?.[0] || user.username?.[0] || '?').toUpperCase()}
            </span>
            <div className="profile-avatar-actions">
              <label className="wpf-secondary file-button">
                Upload avatar
                <input type="file" accept="image/png,image/jpeg,image/gif" hidden onChange={(e) => {
                  const file = e.target.files?.[0];
                  e.target.value = '';
                  if (file) void uploadAvatar(file);
                }} />
              </label>
              {user.avatarUrl && (
                <button className="wpf-danger-ghost" disabled={busy} onClick={() => void removeAvatar()}>
                  Remove avatar
                </button>
              )}
            </div>
          </div>

          <div className="profile-identity">
            <b>{user.nickname || user.username}</b>
            <small>{user.username}</small>
          </div>

          <div className="profile-editor-scroll">
            <div className="profile-field">
              <div className="profile-field-head">
                <label className="wpf-field-label">Nickname</label>
                <span>{nickname.length}/50</span>
              </div>
              <input className="wpf-field" value={nickname} onChange={(e) => setNickname(e.target.value)} maxLength={50} />
            </div>
            <div className="profile-field">
              <div className="profile-field-head">
                <label className="wpf-field-label">Username</label>
                <span>{username.length}/32</span>
              </div>
              <input className="wpf-field" value={username} onChange={(e) => setUsername(e.target.value)} maxLength={32} />
              <p className="profile-hint">3–32 characters: latin letters, digits and _</p>
            </div>
            <div className="profile-field">
              <div className="profile-field-head">
                <label className="wpf-field-label">About</label>
                <span>{bio.length}/300</span>
              </div>
              <textarea className="wpf-field profile-bio" value={bio} onChange={(e) => setBio(e.target.value)} maxLength={300} />
            </div>

            <button className="wpf-ghost profile-signout" onClick={onLogout}>Sign out</button>
          </div>

          <div className="profile-footer">
            <div className="profile-status">{status}</div>
            <button className="wpf-secondary" onClick={onClose}>Cancel</button>
            <button className="wpf-primary" disabled={busy} onClick={() => void save()}>Save changes</button>
          </div>
        </div>
      </div>
    </div>
  );
}

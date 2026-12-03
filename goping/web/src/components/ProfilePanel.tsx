import { useState } from 'react';
import type { ApiClient } from '../api';
import type { UserDto } from '../types';

interface Props {
  api: ApiClient;
  user: UserDto;
  onUser: (user: UserDto) => void;
  onLogout: () => void;
  onClose: () => void;
}

export function ProfilePanel({ api, user, onUser, onLogout, onClose }: Props) {
  const [nickname, setNickname] = useState(user.nickname || '');
  const [username, setUsername] = useState(user.username || '');
  const [bio, setBio] = useState(user.bio || '');
  const [status, setStatus] = useState('');
  const [busy, setBusy] = useState(false);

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

  const upload = async (file: File) => {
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

  return (
    <div className="wpf-panel profile-panel">
      <div className="profile-scroll">
        <div className="profile-content">
          <div className="wpf-heading">Edit profile</div>
          <p className="profile-subtitle">Changes are saved to your GoPing server.</p>

          <div className="profile-avatar-row">
            <span className="profile-avatar">
              {user.avatarDisplayUrl || user.avatarUrl
                ? <img src={api.mediaUrl(user.avatarDisplayUrl || user.avatarUrl!)} alt="" />
                : (user.nickname?.[0] || user.username?.[0] || '?').toUpperCase()}
            </span>
            <div className="profile-avatar-actions">
              <label className="wpf-secondary file-button">
                Upload avatar
                <input type="file" accept="image/*" hidden onChange={(e) => {
                  const file = e.target.files?.[0];
                  if (file) void upload(file);
                }} />
              </label>
              {user.avatarUrl && (
                <button className="wpf-danger-ghost" onClick={() => {
                  void api.deleteAvatar().then((response) => {
                    onUser(response.user);
                    setStatus('Avatar removed.');
                  }).catch((e) => setStatus(e instanceof Error ? e.message : String(e)));
                }}>Remove avatar</button>
              )}
            </div>
          </div>

          <div className="profile-field">
            <label className="wpf-field-label">Nickname</label>
            <input className="wpf-field" value={nickname} onChange={(e) => setNickname(e.target.value)} maxLength={50} />
          </div>
          <div className="profile-field">
            <label className="wpf-field-label">Username</label>
            <input className="wpf-field" value={username} onChange={(e) => setUsername(e.target.value)} maxLength={32} />
            <p className="profile-hint">3–32 characters: latin letters, digits and _</p>
          </div>
          <div className="profile-field">
            <label className="wpf-field-label">Bio</label>
            <textarea className="wpf-field profile-bio" value={bio} onChange={(e) => setBio(e.target.value)} maxLength={300} />
          </div>

          <div className="profile-actions">
            <button className="wpf-primary" disabled={busy} onClick={() => void save()}>Save changes</button>
            <button className="wpf-secondary" onClick={onClose}>Cancel</button>
          </div>
          <button className="wpf-ghost profile-signout" onClick={onLogout}>Sign out</button>
          <div className="profile-status">{status}</div>
        </div>
      </div>
    </div>
  );
}

import { useState } from 'react';
import type { ApiClient } from '../api';
import type { UserDto } from '../types';
import { Icon } from './Icon';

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
    <div className="modal-backdrop" onMouseDown={onClose}>
      <div className="profile-panel" onMouseDown={(e) => e.stopPropagation()}>
        <header>
          <h2>Profile</h2>
          <button onClick={onClose} aria-label="Close"><Icon name="close" size={17} /></button>
        </header>
        <div className="profile-avatar">
          {user.avatarUrl
            ? <img src={api.mediaUrl(user.avatarUrl)} alt="Avatar" />
            : <span>{user.nickname?.[0]?.toUpperCase() || '?'}</span>}
        </div>
        <label className="field"><span>Nickname</span>
          <input value={nickname} onChange={(e) => setNickname(e.target.value)} maxLength={50} />
        </label>
        <label className="field"><span>Username</span>
          <input value={username} onChange={(e) => setUsername(e.target.value)} maxLength={32} />
        </label>
        <label className="field"><span>Bio</span>
          <textarea value={bio} onChange={(e) => setBio(e.target.value)} maxLength={300} rows={3} />
        </label>
        <div className="row">
          <label className="file-button">
            Change avatar
            <input type="file" accept="image/*" hidden onChange={(e) => {
              const file = e.target.files?.[0];
              if (file) void upload(file);
            }} />
          </label>
          <button className="secondary" disabled={busy} onClick={() => void api.deleteAvatar().then((r) => onUser(r.user))}>
            Remove avatar
          </button>
        </div>
        {status && <div className="hint">{status}</div>}
        <div className="row spaced">
          <button className="primary" disabled={busy} onClick={() => void save()}>Save</button>
          <button className="danger" onClick={onLogout}>Sign out</button>
        </div>
      </div>
    </div>
  );
}

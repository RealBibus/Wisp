import { useEffect, useRef, useState } from 'react';
import type { ApiClient } from '../../api/api';
import type { BotDto, SessionDto, UserDto } from '../../types';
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

function formatSessionDate(iso?: string | null): string {
  if (!iso) return '—';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return '—';
  return d.toLocaleString(undefined, {
    day: 'numeric', month: 'short', year: 'numeric',
    hour: '2-digit', minute: '2-digit',
  });
}

export function ProfilePanel({ api, user, onUser, onLogout, onClose }: Props) {
  const [nickname, setNickname] = useState(user.nickname || '');
  const [username, setUsername] = useState(user.username || '');
  const [bio, setBio] = useState(user.bio || '');
  const [birthDate, setBirthDate] = useState(user.birthDate || '');
  const [showBirthDate, setShowBirthDate] = useState(user.showBirthDate ?? false);
  const [status, setStatus] = useState('');
  const [busy, setBusy] = useState(false);

  const [sessions, setSessions] = useState<SessionDto[]>([]);
  const [sessionsLoading, setSessionsLoading] = useState(false);
  const [sessionsError, setSessionsError] = useState('');
  const [confirmDeleteId, setConfirmDeleteId] = useState<string | null>(null);
  const [confirmRevokeOthers, setConfirmRevokeOthers] = useState(false);

  const [bots, setBots] = useState<BotDto[]>([]);
  const [botsLoading, setBotsLoading] = useState(false);
  const [botsError, setBotsError] = useState('');
  const [botName, setBotName] = useState('');
  const [botDescription, setBotDescription] = useState('');
  const [botCreating, setBotCreating] = useState(false);
  const [confirmDeleteBotId, setConfirmDeleteBotId] = useState<string | null>(null);
  const [createdApiKey, setCreatedApiKey] = useState<{ botName: string; apiKey: string } | null>(null);
  const botsRef = useRef<HTMLDivElement>(null);

  const avatarUrl = useCachedUrl(user.avatarDisplayUrl || user.avatarUrl
    ? api.mediaUrl(user.avatarDisplayUrl || user.avatarUrl!)
    : '');
  const bannerRawUrl = user.bannerUrl ? api.mediaUrl(user.bannerUrl) : '';
  const bannerUrl = useCachedUrl(bannerRawUrl);
  const bannerIsVideo = bannerUrl.length > 0 && isVideoUrl(bannerRawUrl);

  const loadSessions = async () => {
    setSessionsLoading(true);
    setSessionsError('');
    try {
      const response = await api.sessions();
      setSessions(response.items || []);
    } catch (e) {
      setSessionsError(e instanceof Error ? e.message : String(e));
    } finally {
      setSessionsLoading(false);
    }
  };

  const loadBots = async () => {
    setBotsLoading(true);
    setBotsError('');
    try {
      const response = await api.bots();
      setBots(response.items || []);
    } catch (e) {
      setBotsError(e instanceof Error ? e.message : String(e));
    } finally {
      setBotsLoading(false);
    }
  };

  useEffect(() => {
    void loadSessions();
    void loadBots();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [api]);

  const deleteSession = async (id: string) => {
    setBusy(true);
    setStatus('');
    try {
      await api.deleteSession(id);
      setSessions((items) => items.filter((s) => s.id !== id));
      setConfirmDeleteId(null);
      setStatus('Session removed.');
    } catch (e) {
      setStatus(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  };

  const revokeOtherSessions = async () => {
    setBusy(true);
    setStatus('');
    try {
      await api.revokeOtherSessions();
      setSessions((items) => items.filter((s) => s.current));
      setConfirmRevokeOthers(false);
      setStatus('Other sessions revoked.');
    } catch (e) {
      setStatus(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  };

  const createBot = async () => {
    const name = botName.trim();
    if (!name) {
      setBotsError('Enter a bot name.');
      return;
    }
    setBotCreating(true);
    setBotsError('');
    try {
      const response = await api.createBot(name, botDescription.trim() || undefined);
      setCreatedApiKey({ botName: response.bot.name, apiKey: response.apiKey });
      setBotName('');
      setBotDescription('');
      await loadBots();
      setStatus('Bot created.');
    } catch (e) {
      setBotsError(e instanceof Error ? e.message : String(e));
    } finally {
      setBotCreating(false);
    }
  };

  const deleteBot = async (id: string) => {
    setBusy(true);
    setStatus('');
    try {
      await api.deleteBot(id);
      setBots((items) => items.filter((b) => b.id !== id));
      setConfirmDeleteBotId(null);
      setStatus('Bot removed.');
    } catch (e) {
      setStatus(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  };

  const save = async () => {
    setBusy(true);
    setStatus('');
    try {
      const response = await api.updateProfile({
        nickname,
        username,
        bio,
        birthDate: birthDate || null,
        showBirthDate,
      });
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

  const copyApiKey = async () => {
    if (!createdApiKey) return;
    try {
      await navigator.clipboard.writeText(createdApiKey.apiKey);
      setStatus('API key copied.');
    } catch {
      setStatus('Could not copy the API key.');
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
            <button
              className="wpf-secondary profile-bots-open"
              style={{ marginTop: 12 }}
              onClick={() => botsRef.current?.scrollIntoView({ behavior: 'smooth', block: 'start' })}
            >
              Wisp Bot Creator
            </button>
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

            <div className="profile-field">
              <div className="profile-field-head">
                <label className="wpf-field-label">Date of birth</label>
              </div>
              <input
                type="date"
                className="wpf-field"
                value={birthDate}
                onChange={(e) => setBirthDate(e.target.value)}
              />
              <label className="wpf-check profile-birthdate-toggle">
                <input
                  type="checkbox"
                  checked={showBirthDate}
                  onChange={(e) => setShowBirthDate(e.target.checked)}
                />
                <span>Show my date of birth to other users</span>
              </label>
            </div>

            <div className="profile-sessions-section">
              <div className="profile-field-head">
                <label className="wpf-field-label">Sessions</label>
                <div style={{ display: 'flex', gap: 6 }}>
                  {sessions.some((s) => !s.current) && (
                    <button
                      className="wpf-ghost small"
                      onClick={() => setConfirmRevokeOthers(true)}
                      disabled={busy || sessionsLoading}
                    >
                      Revoke others
                    </button>
                  )}
                  <button className="wpf-ghost small" onClick={() => void loadSessions()} disabled={sessionsLoading}>
                    {sessionsLoading ? 'Loading…' : 'Refresh'}
                  </button>
                </div>
              </div>
              {sessionsError && <div className="profile-sessions-error">{sessionsError}</div>}
              {sessionsLoading && sessions.length === 0 ? (
                <div className="profile-sessions-loading">Loading sessions…</div>
              ) : sessions.length === 0 ? (
                <div className="profile-sessions-empty">No active sessions found.</div>
              ) : (
                <div className="profile-sessions-list">
                  {sessions.map((s) => (
                    <div key={s.id} className={`profile-session-item${s.current ? ' current' : ''}`}>
                      <div className="profile-session-info">
                        <div className="profile-session-title">
                          <b>{s.device || s.platform || 'Unknown device'}</b>
                          {s.current && <span className="profile-session-current-badge">Current</span>}
                        </div>
                        <div className="profile-session-meta">
                          {s.platform && <span>{s.platform}</span>}
                          {s.ip && <span>IP: {s.ip}</span>}
                          {s.city && <span>{s.city}</span>}
                        </div>
                        {s.userAgent && <div className="profile-session-ua" title={s.userAgent}>{s.userAgent}</div>}
                        <div className="profile-session-dates">
                          <span>Created: {formatSessionDate(s.createdAt)}</span>
                          <span>Last seen: {formatSessionDate(s.lastSeenAt)}</span>
                        </div>
                      </div>
                      {s.current ? (
                        <span className="profile-session-current-note">This device</span>
                      ) : confirmDeleteId === s.id ? (
                        <div className="profile-session-confirm">
                          <span>Remove this session?</span>
                          <button className="wpf-danger-ghost small" disabled={busy} onClick={() => void deleteSession(s.id)}>Yes</button>
                          <button className="wpf-ghost small" onClick={() => setConfirmDeleteId(null)}>No</button>
                        </div>
                      ) : (
                        <button
                          className="wpf-danger-ghost small profile-session-delete"
                          disabled={busy}
                          title="Remove this session"
                          onClick={() => setConfirmDeleteId(s.id)}
                        >
                          Remove
                        </button>
                      )}
                    </div>
                  ))}
                </div>
              )}
              {confirmRevokeOthers && (
                <div className="profile-session-confirm" style={{ marginTop: 8 }}>
                  <span>Revoke all other sessions?</span>
                  <button className="wpf-danger-ghost small" disabled={busy} onClick={() => void revokeOtherSessions()}>Yes</button>
                  <button className="wpf-ghost small" onClick={() => setConfirmRevokeOthers(false)}>No</button>
                </div>
              )}
            </div>

            <div ref={botsRef} className="profile-bots-section">
              <div className="profile-field-head">
                <label className="wpf-field-label">WISP BOT CREATOR</label>
                <button className="wpf-ghost small" onClick={() => void loadBots()} disabled={botsLoading}>
                  {botsLoading ? 'Loading…' : 'Refresh'}
                </button>
              </div>

              <div className="profile-bot-create">
                <input
                  className="wpf-field"
                  placeholder="Bot name"
                  value={botName}
                  onChange={(e) => setBotName(e.target.value)}
                  maxLength={50}
                />
                <input
                  className="wpf-field"
                  placeholder="Description (optional)"
                  value={botDescription}
                  onChange={(e) => setBotDescription(e.target.value)}
                  maxLength={200}
                />
                <button
                  className="wpf-primary"
                  disabled={botCreating || !botName.trim()}
                  onClick={() => void createBot()}
                >
                  {botCreating ? 'Creating…' : 'Create bot'}
                </button>
              </div>
              {botsError && <div className="profile-bots-error">{botsError}</div>}

              {createdApiKey && (
                <div className="profile-bot-apikey">
                  <div className="profile-bot-apikey-head">
                    <b>Bot «{createdApiKey.botName}» created!</b>
                    <button className="wpf-ghost small" onClick={() => setCreatedApiKey(null)}>Dismiss</button>
                  </div>
                  <div className="profile-bot-apikey-value">
                    <code>{createdApiKey.apiKey}</code>
                    <button className="wpf-ghost small" onClick={() => void copyApiKey()}>Copy</button>
                  </div>
                  <p className="profile-bot-apikey-note">
                    Save this API key — it won't be shown again. Use it to connect your bot:
                  </p>
                  <ul className="profile-bot-apikey-instructions">
                    <li>Base URL: <code>{api.server}/api/v1</code></li>
                    <li>Header: <code>X-Bot-Api-Key: {createdApiKey.apiKey}</code></li>
                    <li>Send message: <code>{'POST /api/v1/bot-api/{botId}/send'}</code> with <code>{'{"userId": "...", "text": "..."}'}</code></li>
                  </ul>
                </div>
              )}

              {botsLoading && bots.length === 0 ? (
                <div className="profile-bots-loading">Loading bots…</div>
              ) : bots.length === 0 ? (
                <div className="profile-bots-empty">No bots yet. Create your first Wisp bot above.</div>
              ) : (
                <div className="profile-bots-list">
                  {bots.map((b) => (
                    <div key={b.id} className="profile-bot-item">
                      <div className="profile-bot-info">
                        <div className="profile-bot-title">
                          <b>{b.name}</b>
                        </div>
                        {b.description && <div className="profile-bot-description">{b.description}</div>}
                        {b.createdAt && (
                          <div className="profile-bot-created">Created: {formatSessionDate(b.createdAt)}</div>
                        )}
                      </div>
                      {confirmDeleteBotId === b.id ? (
                        <div className="profile-bot-confirm">
                          <span>Remove?</span>
                          <button className="wpf-danger-ghost small" disabled={busy} onClick={() => void deleteBot(b.id)}>Yes</button>
                          <button className="wpf-ghost small" onClick={() => setConfirmDeleteBotId(null)}>No</button>
                        </div>
                      ) : (
                        <button
                          className="wpf-danger-ghost small profile-bot-delete"
                          disabled={busy}
                          onClick={() => setConfirmDeleteBotId(b.id)}
                        >
                          Remove
                        </button>
                      )}
                    </div>
                  ))}
                </div>
              )}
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

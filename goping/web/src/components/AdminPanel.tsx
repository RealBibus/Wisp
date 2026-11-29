import { useEffect, useState } from 'react';
import { ApiError, type ApiClient } from '../api';
import type { AdminTokenDto, LimitsDto } from '../types';
import { Icon } from './Icon';

interface Props {
  api: ApiClient;
  secret: string;
  onSecretChange: (value: string) => void;
  onLimits: (limits: LimitsDto) => void;
  onClose: () => void;
}

export function AdminPanel({ api, secret, onSecretChange, onLimits, onClose }: Props) {
  const [tab, setTab] = useState<'tokens' | 'logs' | 'limits'>('tokens');
  const [tokens, setTokens] = useState<AdminTokenDto[]>([]);
  const [logs, setLogs] = useState<string[]>([]);
  const [label, setLabel] = useState('');
  const [newToken, setNewToken] = useState('');
  const [limits, setLimits] = useState<LimitsDto>({
    maxTextLength: 4000, maxVoiceSeconds: 300, maxCallMinutes: 0, maxFileBytes: 524288000,
  });
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    if (!secret) return;
    void api.config()
      .then((response) => setLimits(response.limits))
      .catch(() => { /* admin secret may not be set yet */ });
  }, [api, secret]);

  const run = async (action: () => Promise<void>) => {
    setBusy(true);
    setError('');
    try {
      await action();
    } catch (e) {
      setError(e instanceof ApiError ? e.message : e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  };

  const loadTokens = () => run(async () => {
    const response = await api.adminTokens(secret);
    setTokens(response.items || []);
  });

  const loadLogs = () => run(async () => {
    const response = await api.adminLogs(secret, 200);
    setLogs(response.lines || []);
  });

  const issue = () => run(async () => {
    const response = await api.issueAdminToken(secret, label || 'web');
    setNewToken(response.value);
    setLabel('');
    await loadTokens();
  });

  const saveLimits = () => run(async () => {
    const updated = await api.updateLimits(secret, limits);
    setLimits(updated);
    onLimits(updated);
  });

  return (
    <div className="modal-backdrop" onMouseDown={onClose}>
      <div className="admin-panel" onMouseDown={(e) => e.stopPropagation()}>
        <header>
          <h2>Admin panel</h2>
          <button onClick={onClose} aria-label="Close"><Icon name="close" size={17} /></button>
        </header>
        <label className="field">
          <span>Admin secret</span>
          <input type="password" value={secret} onChange={(e) => onSecretChange(e.target.value)} />
        </label>
        <nav className="tabs">
          <button className={tab === 'tokens' ? 'active' : ''} onClick={() => setTab('tokens')}>Tokens</button>
          <button className={tab === 'logs' ? 'active' : ''} onClick={() => { setTab('logs'); void loadLogs(); }}>Logs</button>
          <button className={tab === 'limits' ? 'active' : ''} onClick={() => setTab('limits')}>Limits</button>
        </nav>

        {error && <div className="error-box">{error}</div>}

        {tab === 'tokens' && (
          <section>
            <div className="row">
              <input placeholder="Label" value={label} onChange={(e) => setLabel(e.target.value)} />
              <button className="primary" disabled={busy} onClick={() => void loadTokens()}>Load</button>
              <button className="secondary" disabled={busy} onClick={() => void issue()}>Issue</button>
            </div>
            {newToken && <div className="token-reveal">New token: <code>{newToken}</code></div>}
            <div className="admin-list">
              {tokens.map((token) => (
                <div key={token.id} className="admin-item">
                  <span>{token.label || 'token'} · {token.createdAt || ''}</span>
                  <button
                    disabled={busy}
                    onClick={() => run(async () => {
                      await api.revokeAdminToken(secret, token.id);
                      setTokens((items) => items.filter((item) => item.id !== token.id));
                    })}
                  >Revoke</button>
                </div>
              ))}
            </div>
          </section>
        )}

        {tab === 'logs' && (
          <section>
            <button className="secondary" disabled={busy} onClick={() => void loadLogs()}>Refresh logs</button>
            <pre className="log-view">{logs.join('\n')}</pre>
          </section>
        )}

        {tab === 'limits' && (
          <section className="limits-form">
            <label className="field"><span>Max text length</span>
              <input type="number" value={limits.maxTextLength}
                onChange={(e) => setLimits({ ...limits, maxTextLength: Number(e.target.value) })} />
            </label>
            <label className="field"><span>Max voice seconds</span>
              <input type="number" value={limits.maxVoiceSeconds}
                onChange={(e) => setLimits({ ...limits, maxVoiceSeconds: Number(e.target.value) })} />
            </label>
            <label className="field"><span>Max call minutes (0 = unlimited)</span>
              <input type="number" value={limits.maxCallMinutes}
                onChange={(e) => setLimits({ ...limits, maxCallMinutes: Number(e.target.value) })} />
            </label>
            <label className="field"><span>Max file bytes</span>
              <input type="number" value={limits.maxFileBytes}
                onChange={(e) => setLimits({ ...limits, maxFileBytes: Number(e.target.value) })} />
            </label>
            <button className="primary" disabled={busy} onClick={() => void saveLimits()}>Save limits</button>
          </section>
        )}
      </div>
    </div>
  );
}

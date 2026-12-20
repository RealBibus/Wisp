import { useState } from 'react';
import { ApiError, type ApiClient } from '../../api/api';
import type { AdminTokenDto, AdminUserDto, LimitsDto, ServiceToggleDto } from '../../types';

interface Props {
  api: ApiClient;
  secret: string;
  onSecretChange: (value: string) => void;
  onLimits: (limits: LimitsDto) => void;
  onClose: () => void;
}

export function AdminPanel({ api, secret, onSecretChange, onClose }: Props) {
  const [tokens, setTokens] = useState<AdminTokenDto[]>([]);
  const [logs, setLogs] = useState<string[]>([]);
  const [label, setLabel] = useState('');
  const [newToken, setNewToken] = useState('');
  const [services, setServices] = useState<ServiceToggleDto[]>([]);
  const [userId, setUserId] = useState('');
  const [adminUser, setAdminUser] = useState<AdminUserDto | null>(null);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);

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

  const loadLogs = () => run(async () => {
    const response = await api.adminLogs(secret, 200);
    setLogs(response.lines || []);
  });

  const loadTokens = () => run(async () => {
    const response = await api.adminTokens(secret);
    setTokens(response.items || []);
  });

  const issue = () => run(async () => {
    const response = await api.issueAdminToken(secret, label || 'web');
    setNewToken(response.value);
    setLabel('');
    await loadTokens();
  });

  const loadServices = () => run(async () => {
    const response = await api.adminServices(secret);
    setServices(response.items || []);
  });

  const toggleService = (item: ServiceToggleDto) => run(async () => {
    const updated = await api.updateServiceToggle(secret, item.service, !item.enabled);
    setServices((items) => items.map((s) => (s.service === updated.service ? updated : s)));
  });

  const loadAdminUser = () => run(async () => {
    const found = await api.adminUser(secret, userId.trim());
    setAdminUser(found);
  });

  const setAdminRole = (admin: boolean) => run(async () => {
    if (!adminUser) return;
    const updated = await api.setUserAdmin(secret, adminUser.id, admin);
    setAdminUser(updated);
  });

  return (
    <div className="wpf-modal-backdrop" onMouseDown={onClose}>
      <div className="wpf-admin-card" onMouseDown={(e) => e.stopPropagation()}>
        <h2>Admin panel</h2>
        <div className="admin-row">
          <input type="password" placeholder="Admin secret" value={secret} onChange={(e) => onSecretChange(e.target.value)} />
          <button className="wpf-secondary" disabled={busy} onClick={() => void loadLogs()}>Load logs</button>
        </div>
        <div className="admin-logs-list">{logs.join('\n')}</div>
        <div className="admin-row">
          <input placeholder="Token label" value={label} onChange={(e) => setLabel(e.target.value)} />
          <button className="wpf-primary" disabled={busy} onClick={() => void issue()}>Issue token</button>
          <button className="wpf-ghost" disabled={busy} onClick={() => void loadTokens()}>Load tokens</button>
        </div>
        <input className="wpf-field admin-token-field" readOnly value={newToken} placeholder="Issued token" />
        <div className="admin-token-list">
          {tokens.map((token) => (
            <div key={token.id} className="admin-item">
              <span>{token.label || 'token'} · {token.createdAt || ''}</span>
              <button className="wpf-ghost" disabled={busy} onClick={() => void run(async () => {
                await api.revokeAdminToken(secret, token.id);
                setTokens((items) => items.filter((item) => item.id !== token.id));
              })}>Revoke</button>
            </div>
          ))}
        </div>
        <div className="admin-row">
          <button className="wpf-secondary" disabled={busy} onClick={() => void loadServices()}>Load services</button>
        </div>
        <div className="admin-token-list">
          {services.map((item) => (
            <div key={item.service} className="admin-item">
              <label>
                <input
                  type="checkbox"
                  checked={item.enabled}
                  disabled={busy}
                  onChange={() => void toggleService(item)}
                />{' '}
                {item.service}
              </label>
            </div>
          ))}
        </div>
        <div className="admin-row">
          <input
            placeholder="User ID"
            value={userId}
            onChange={(e) => setUserId(e.target.value)}
          />
          <button className="wpf-ghost" disabled={busy || !userId.trim()} onClick={() => void loadAdminUser()}>Load user</button>
        </div>
        {adminUser && (
          <div className="admin-item">
            <span>{adminUser.username} ({adminUser.nickname || adminUser.id}) — {adminUser.isAdmin ? 'admin' : 'user'}</span>
            <button className="wpf-ghost" disabled={busy} onClick={() => void setAdminRole(!adminUser.isAdmin)}>
              {adminUser.isAdmin ? 'Remove admin' : 'Make admin'}
            </button>
          </div>
        )}
        <div className="admin-status">{error}</div>
        <div className="admin-close-row"><button className="wpf-ghost" onClick={onClose}>Close</button></div>
      </div>
    </div>
  );
}

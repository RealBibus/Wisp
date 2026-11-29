import { useEffect, useRef, useState } from 'react';
import { ApiClient, ApiError, DEFAULT_SERVER, SERVER_PRESETS } from '../api';
import type { AuthResponse, Session } from '../types';
import { Icon } from './Icon';

interface Props {
  api: ApiClient;
  servers: string[];
  onServersChange: (servers: string[]) => void;
  onLoggedIn: (session: Session) => void;
}

export function LoginScreen({ api, servers, onServersChange, onLoggedIn }: Props) {
  const [server, setServer] = useState(api.server || DEFAULT_SERVER);
  const [token, setToken] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [githubUrl, setGithubUrl] = useState('');
  const [githubStatus, setGithubStatus] = useState('');
  const pollRef = useRef<number | null>(null);

  useEffect(() => () => {
    if (pollRef.current !== null) window.clearInterval(pollRef.current);
  }, []);

  const rememberServer = (value: string) => {
    const normalized = value.trim().replace(/\/+$/, '') || DEFAULT_SERVER;
    setServer(normalized);
    api.setServer(normalized);
    if (!servers.includes(normalized)) onServersChange([...servers, normalized]);
  };

  const finish = (session: Session) => {
    setError('');
    onLoggedIn(session);
  };

  const login = async () => {
    const value = token.trim();
    if (!value) {
      setError('Enter a GOPING token.');
      return;
    }
    if (!/^GOPING-[A-Za-z0-9_-]{12}$/.test(value)) {
      setError('The token must look like GOPING-XXXXXXXXXXXX (12 characters after the prefix).');
      return;
    }
    setBusy(true);
    setError('');
    try {
      rememberServer(server);
      finish(await api.loginWithToken(token));
    } catch (e) {
      setError(message(e));
    } finally {
      setBusy(false);
    }
  };

  const startGithub = async () => {
    setBusy(true);
    setError('');
    setGithubStatus('Opening GitHub…');
    try {
      rememberServer(server);
      const start = await api.githubStart();
      setGithubUrl(start.authorizeUrl);
      setGithubStatus('Waiting for authorization…');
      window.open(start.authorizeUrl, '_blank', 'noopener,noreferrer');
      if (pollRef.current !== null) window.clearInterval(pollRef.current);
      pollRef.current = window.setInterval(async () => {
        try {
          const result = await api.githubPoll(start.state);
          if (result.status === 'ready' && result.auth) {
            if (pollRef.current !== null) window.clearInterval(pollRef.current);
            pollRef.current = null;
            setGithubStatus('Authorized.');
            finish(api.completeGithub(result.auth));
          } else if (result.status === 'expired' || result.status === 'error') {
            if (pollRef.current !== null) window.clearInterval(pollRef.current);
            pollRef.current = null;
            setGithubStatus('GitHub login expired.');
          }
        } catch (e) {
          setGithubStatus(message(e));
        }
      }, 1500);
    } catch (e) {
      setError(message(e));
      setGithubStatus('');
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="login-screen">
      <div className="login-card">
        <div className="brand">
          <span className="brand-mark"><Icon name="logo" size={24} /></span>
          <div>
            <h1>GoPing</h1>
            <p>Messenger on your own server</p>
          </div>
        </div>

        <label className="field">
          <span>Server</span>
          <input
            list="goping-servers"
            value={server}
            onChange={(e) => setServer(e.target.value)}
            onBlur={() => rememberServer(server)}
            placeholder="http://26.68.224.240:8080"
          />
          <datalist id="goping-servers">
            {Array.from(new Set([...SERVER_PRESETS, ...servers])).map((item) => (
              <option key={item} value={item} />
            ))}
          </datalist>
          <div className="server-presets">
            {Array.from(new Set([...SERVER_PRESETS, ...servers])).map((item) => (
              <button
                key={item}
                type="button"
                className={server === item ? 'active' : ''}
                onClick={() => rememberServer(item)}
              >
                {item === DEFAULT_SERVER ? 'Local' : item.replace(/^https?:\/\//, '').replace(/:\d+$/, '')}
              </button>
            ))}
          </div>
        </label>

        <label className="field">
          <span>Server token</span>
          <input
            type="password"
            value={token}
            onChange={(e) => setToken(e.target.value)}
            onKeyDown={(e) => { if (e.key === 'Enter') void login(); }}
            placeholder="GOPING-XXXXXXXXXXXX"
          />
        </label>

        {error && (
          <div className="error-box">
            {error}
            {/fetch|network|failed|timeout/i.test(error) && (
              <div className="hint">Check the server address above. A local server is usually http://localhost:8080.</div>
            )}
            {/token|invalid|401/i.test(error) && (
              <div className="hint">The token must be exactly GOPING- followed by 12 characters, and must be issued by this server.</div>
            )}
          </div>
        )}

        <button className="primary wide" disabled={busy} onClick={() => void login()}>
          {busy ? 'Signing in…' : 'Sign in'}
        </button>

        <div className="divider"><span>or</span></div>

        <button className="secondary wide" disabled={busy} onClick={() => void startGithub()}>
          Continue with GitHub
        </button>
        {githubUrl && (
          <div className="hint">
            {githubStatus}{' '}
            <a href={githubUrl} target="_blank" rel="noreferrer">Open authorization page</a>
          </div>
        )}
        <p className="fineprint">
          Ask the server admin for a token. The token is only stored in this browser.
        </p>
      </div>
    </div>
  );
}

function message(error: unknown): string {
  if (error instanceof ApiError) return error.message;
  return error instanceof Error ? error.message : String(error);
}

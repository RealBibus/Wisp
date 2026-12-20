import { useEffect, useRef, useState } from 'react';
import { ApiClient, ApiError, DEFAULT_SERVER } from '../../api/api';
import type { Session } from '../../types';
import { TelegramLogin } from './TelegramLogin';

interface Props {
  api: ApiClient;
  servers: string[];
  onServersChange: (servers: string[]) => void;
  onLoggedIn: (session: Session) => void;
}

export function LoginScreen({ api, servers: _servers, onServersChange: _onServersChange, onLoggedIn }: Props) {
  const [server] = useState(api.server || DEFAULT_SERVER);
  const [token, setToken] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [githubUrl, setGithubUrl] = useState('');
  const [githubStatus, setGithubStatus] = useState('');
  const pollRef = useRef<number | null>(null);

  useEffect(() => () => {
    if (pollRef.current !== null) window.clearInterval(pollRef.current);
  }, []);

  const finish = (session: Session) => {
    setError('');
    onLoggedIn(session);
  };

  const login = async () => {
    const value = token.trim();
    if (!value) {
      setError('Enter a WISP token.');
      return;
    }
    if (!/^WISP-[A-Za-z0-9_-]{12}$/.test(value)) {
      setError('The token must look like WISP-XXXXXXXXXXXX (12 characters after the prefix).');
      return;
    }
    setBusy(true);
    setError('');
    try {
      api.setServer(server);
      finish(await api.loginWithToken(value));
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
      api.setServer(server);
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
        <div className="login-titlebar">
          <div className="login-brand">
            <span className="accent-dot" />
            <span>Wisp</span>
          </div>
        </div>

        <div className="login-main">
          <div className="login-copy">
            <h1>Welcome</h1>
            <p>A local messenger for you and your friends.</p>

            <button className="wpf-primary github-button" disabled={busy} onClick={() => void startGithub()}>
              <svg width="16" height="16" viewBox="0 0 16 16" aria-hidden="true">
                <path fill="#FFFFFF" d="M8 0C3.58 0 0 3.58 0 8c0 3.54 2.29 6.53 5.47 7.59.4.07.55-.17.55-.38 0-.19-.01-.82-.01-1.49-2.01.37-2.53-.49-2.69-.94-.09-.23-.48-.94-.82-1.13-.28-.15-.68-.52-.01-.53.63-.01 1.08.58 1.23.82.72 1.21 1.87.87 2.33.66.07-.52.28-.87.51-1.07-1.78-.2-3.64-.89-3.64-3.95 0-.87.31-1.59.82-2.15-.08-.2-.36-1.02.08-2.12 0 0 .67-.21 2.2.82.64-.18 1.32-.27 2-.27.68 0 1.36.09 2 .27 1.53-1.04 2.2-.82 2.2-.82.44 1.1.16 1.92.08 2.12.51.56.82 1.27.82 2.15 0 3.07-1.87 3.75-3.65 3.95.29.25.54.73.54 1.48 0 1.07-.01 1.93-.01 2.2 0 .21.15.46.55.38A8.012 8.012 0 0016 8c0-4.42-3.58-8-8-8z" />
              </svg>
              <span>Continue with GitHub</span>
            </button>

            <TelegramLogin api={api} onLoggedIn={finish} onError={setError} />

            <div className="login-divider"><span>or use a server token</span></div>

            <div className="wpf-field-label login-field-label">Server token</div>
            <div className="token-field">
              <input
                value={token}
                onChange={(e) => setToken(e.target.value)}
                onKeyDown={(e) => { if (e.key === 'Enter') void login(); }}
                maxLength={19}
                placeholder=""
                spellCheck={false}
              />
              {!token && <span className="token-placeholder">WISP-XXXXXXXXXXXX</span>}
            </div>
            <button className="wpf-secondary login-token-button" disabled={busy} onClick={() => void login()}>
              Sign in with token
            </button>
            <div className="login-status">
              {error && <div className="login-error">{error}</div>}
              {githubUrl && (
                <>
                  <div>{githubStatus}</div>
                  <a href={githubUrl} target="_blank" rel="noreferrer">Open authorization page</a>
                </>
              )}
            </div>
          </div>

          <p className="login-footer-note">
            The token is issued by your server admin and stored encrypted on this PC.
          </p>
        </div>

      </div>
    </div>
  );
}

function message(error: unknown): string {
  if (error instanceof ApiError) return error.message;
  return error instanceof Error ? error.message : String(error);
}

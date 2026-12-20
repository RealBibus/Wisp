import { useEffect, useRef, useState } from 'react';
import type { ApiClient } from '../../api/api';
import type { Session, TelegramAuthDto } from '../../types';

interface Props {
  api: ApiClient;
  onLoggedIn: (session: Session) => void;
  onError: (message: string) => void;
}

declare global {
  interface Window {
    onTelegramAuth?: (user: TelegramAuthDto) => void;
  }
}

const BOT_USERNAME = import.meta.env.VITE_TELEGRAM_BOT_USERNAME as string | undefined;
let scriptPromise: Promise<void> | null = null;

function loadTelegramScript(): Promise<void> {
  if (scriptPromise) return scriptPromise;
  scriptPromise = new Promise((resolve, reject) => {
    const existing = document.querySelector<HTMLScriptElement>('script[data-telegram-widget]');
    if (existing) {
      if (existing.dataset.loaded === '1') { resolve(); return; }
      existing.addEventListener('load', () => resolve());
      existing.addEventListener('error', () => reject(new Error('Failed to load Telegram widget')));
      return;
    }
    const script = document.createElement('script');
    script.src = 'https://telegram.org/js/telegram-widget.js?22';
    script.async = true;
    script.dataset.telegramWidget = '1';
    script.onload = () => {
      script.dataset.loaded = '1';
      resolve();
    };
    script.onerror = () => reject(new Error('Failed to load Telegram widget'));
    document.head.appendChild(script);
  });
  return scriptPromise;
}

export function TelegramLogin({ api, onLoggedIn, onError }: Props) {
  const containerRef = useRef<HTMLDivElement>(null);
  const [ready, setReady] = useState(false);
  const [failed, setFailed] = useState(false);

  // Fallback flow state (when VITE_TELEGRAM_BOT_USERNAME is not set)
  const [fallbackBusy, setFallbackBusy] = useState(false);
  const [fallbackStatus, setFallbackStatus] = useState('');
  const pollRef = useRef<number | null>(null);

  useEffect(() => {
    if (!BOT_USERNAME) return;
    let cancelled = false;

    const previousCallback = window.onTelegramAuth;
    window.onTelegramAuth = (user: TelegramAuthDto) => {
      if (previousCallback) previousCallback(user);
      api.loginWithTelegram(user)
        .then((session) => onLoggedIn(session))
        .catch((e) => onError(e instanceof Error ? e.message : String(e)));
    };

    loadTelegramScript()
      .then(() => {
        if (cancelled || !containerRef.current) return;
        containerRef.current.innerHTML = '';
        const widget = document.createElement('div');
        widget.dataset.telegramLogin = BOT_USERNAME;
        widget.dataset.size = 'large';
        widget.dataset.authUrl = '';
        widget.dataset.requestAccess = 'write';
        containerRef.current.appendChild(widget);
        setReady(true);
      })
      .catch(() => {
        if (!cancelled) setFailed(true);
      });

    return () => {
      cancelled = true;
      window.onTelegramAuth = previousCallback;
    };
  }, [api, onLoggedIn, onError]);

  useEffect(() => () => {
    if (pollRef.current !== null) window.clearInterval(pollRef.current);
  }, []);

  const startFallback = async () => {
    setFallbackBusy(true);
    setFallbackStatus('');
    onError('');
    try {
      const start = await api.telegramStart();
      window.open(start.link, '_blank', 'noopener,noreferrer');
      setFallbackStatus('Waiting for authorization…');
      if (pollRef.current !== null) window.clearInterval(pollRef.current);

      const expiresAt = Date.parse(start.expiresAt);
      const deadline = Number.isFinite(expiresAt) ? expiresAt : Date.now() + 5 * 60_000;

      pollRef.current = window.setInterval(async () => {
        if (Date.now() > deadline) {
          if (pollRef.current !== null) window.clearInterval(pollRef.current);
          pollRef.current = null;
          setFallbackBusy(false);
          setFallbackStatus('Telegram login expired. Please try again.');
          return;
        }
        try {
          const result = await api.telegramPoll(start.state);
          if (result.status === 'ready' && result.auth) {
            if (pollRef.current !== null) window.clearInterval(pollRef.current);
            pollRef.current = null;
            setFallbackBusy(false);
            setFallbackStatus('');
            onLoggedIn(api.completeTelegram(result.auth));
          } else if (result.status === 'expired' || result.status === 'error') {
            if (pollRef.current !== null) window.clearInterval(pollRef.current);
            pollRef.current = null;
            setFallbackBusy(false);
            setFallbackStatus('Telegram login failed. Please try again.');
          }
        } catch (e) {
          if (pollRef.current !== null) window.clearInterval(pollRef.current);
          pollRef.current = null;
          setFallbackBusy(false);
          setFallbackStatus(e instanceof Error ? e.message : String(e));
        }
      }, 1500);
    } catch (e) {
      setFallbackBusy(false);
      onError(e instanceof Error ? e.message : String(e));
    }
  };

  // Widget mode: VITE_TELEGRAM_BOT_USERNAME is set
  if (BOT_USERNAME) {
    if (failed) return null;
    return (
      <div className="telegram-login">
        <div className="telegram-login-label">or continue with Telegram</div>
        <div ref={containerRef} className="telegram-login-widget" />
        {ready && <div className="telegram-login-hint">Click the button to sign in with your Telegram account</div>}
      </div>
    );
  }

  // Fallback mode: button + polling
  return (
    <div className="telegram-login">
      <div className="telegram-login-label">or continue with Telegram</div>
      <button
        className="wpf-primary telegram-fallback-button"
        disabled={fallbackBusy}
        onClick={() => void startFallback()}
      >
        <svg width="16" height="16" viewBox="0 0 24 24" aria-hidden="true" style={{ marginRight: 8 }}>
          <path fill="#FFFFFF" d="M9.04 15.31l-.38 5.32c.54 0 .78-.23 1.06-.5l2.55-2.44 5.28 3.87c.97.53 1.66.25 1.92-.9l3.48-16.32c.31-1.42-.51-1.97-1.45-1.62L1.7 10.9c-1.39.54-1.37 1.32-.24 1.67l5.18 1.62 12-7.56c.56-.37 1.08-.17.66.2l-10.26 9.48z"/>
        </svg>
        <span>{fallbackBusy ? 'Waiting…' : 'Continue with Telegram'}</span>
      </button>
      {fallbackStatus && <div className="telegram-login-hint">{fallbackStatus}</div>}
    </div>
  );
}

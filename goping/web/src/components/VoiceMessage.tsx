import { useEffect, useRef, useState } from 'react';
import type { ApiClient } from '../api';
import type { MessageDto } from '../types';
import { cachedMediaUrl } from '../mediaCache';
import { Icon } from './Icon';
import { renderVoiceWav16k } from '../voiceFeatures';
import {
  cycleVoiceSpeed,
  formatDuration,
  getVoiceSpeed,
  markVoiceListened,
  parseVoice,
  setVoiceSpeed,
  subscribeVoiceSpeed,
  wasVoiceListened,
} from '../utils';

interface Props {
  api: ApiClient;
  message: MessageDto;
  autoDownload: boolean;
}

export function VoiceMessage({ api, message, autoDownload }: Props) {
  const voice = parseVoice(message);
  const fallbackDuration = voice?.durationSec || 0;
  const audioRef = useRef<HTMLAudioElement>(null);
  const dragging = useRef(false);
  const [duration, setDuration] = useState(fallbackDuration);
  const [position, setPosition] = useState(0);
  const [playing, setPlaying] = useState(false);
  const [requested, setRequested] = useState(autoDownload);
  const [speed, setSpeed] = useState(() => getVoiceSpeed());
  const [listened, setListened] = useState(() => wasVoiceListened(message.id));
  const [error, setError] = useState('');
  // Расшифровка голосового: '' — ещё не запрашивали; null — модель не знает текст.
  const [transcript, setTranscript] = useState<string | null>(null);
  const [transcriptSource, setTranscriptSource] = useState('');
  const [transcribing, setTranscribing] = useState(false);
  const wavRef = useRef<Blob | null>(null);
  const transcriptFetched = useRef(false);
  const shouldLoad = autoDownload || requested;

  useEffect(() => { if (autoDownload) setRequested(true); }, [autoDownload]);

  // Уже сохранённая расшифровка (своя правка или гипотеза модели) — показать сразу.
  useEffect(() => {
    if (transcriptFetched.current) return;
    transcriptFetched.current = true;
    void api.getVoiceTranscript(message.id)
      .then((result) => {
        if (result.text) {
          setTranscript(result.text);
          setTranscriptSource(result.source);
        }
      })
      .catch(() => { /* нет расшифровки — покажем кнопку */ });
  }, [api, message.id]);

  // Расшифровка пришла по realtime (например, собеседник поправил текст).
  useEffect(() => {
    if (message.transcript?.text) {
      setTranscript(message.transcript.text);
      setTranscriptSource(message.transcript.source || 'user');
    }
  }, [message.transcript?.text, message.transcript?.source]);

  useEffect(() => { if (autoDownload) setRequested(true); }, [autoDownload]);

  useEffect(() => () => {
    audioRef.current?.pause();
  }, []);

  useEffect(() => {
    if (shouldLoad && audioRef.current && voice) {
      const source = api.mediaUrl(voice.url || '');
      void cachedMediaUrl(source).then((value) => { if (audioRef.current) audioRef.current.src = value; });
    }
  }, [api, voice?.url, shouldLoad]);

  // Одна скорость на все голосовые сообщения; изменение сразу видно всем.
  useEffect(() => {
    if (audioRef.current) audioRef.current.playbackRate = speed;
    return subscribeVoiceSpeed(setSpeed);
  }, [speed]);

  if (!voice) {
    return <span className="plain-text">{message.text}</span>;
  }

  // ---------- расшифровка ----------

  const analyze = async () => {
    if (transcribing || !voice) return;
    setTranscribing(true);
    setError('');
    try {
      const source = api.mediaUrl(voice.url || '');
      const resolved = await cachedMediaUrl(source);
      const response = await fetch(resolved || source);
      const bytes = await response.arrayBuffer();
      if (!wavRef.current) {
        wavRef.current = await renderVoiceWav16k(bytes);
      }
      const result = await api.recognizeVoice(message.id, wavRef.current);
      setTranscript(result.text || '');
      setTranscriptSource(result.source || 'none');
    } catch (e) {
      setTranscript('');
      setTranscriptSource('none');
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setTranscribing(false);
    }
  };

  const transcriptBlock = (
    <div className="voice-transcript">
      {transcribing ? (
        <span className="voice-transcript-status"><Icon name="refresh" size={13} className="spin" /> Распознаю…</span>
      ) : transcript === null || transcript === '' ? (
        <>
          <button className="voice-transcript-button" onClick={() => void analyze()} title="Расшифровать голосовое">
            <Icon name="message" size={13} /> Расшифровать
          </button>
          {transcript !== null && transcript === '' && (
            <span className="voice-transcript-hint">Речь не распознана</span>
          )}
        </>
      ) : (
        <span className="voice-transcript-text">«{transcript}»</span>
      )}
    </div>
  );

  if (!shouldLoad) {
    return (
      <>
      <div className="voice-message voice-download">
        <button
          className="voice-play"
          onClick={() => setRequested(true)}
          aria-label="Download voice message"
          title="Download"
        >
          <Icon name="download" size={15} />
        </button>
        <div className="voice-body">
          <div className="voice-download-copy">
            <b>Voice message</b>
            <small>{formatDuration(duration)} · tap to download</small>
          </div>
        </div>
      </div>
      {transcriptBlock}
    </>
  );
  }

  const audio = audioRef.current;
  const markListened = () => {
    markVoiceListened(message.id);
    setListened(true);
  };

  const toggle = async () => {
    if (!audio) return;
    setError('');
    audio.playbackRate = speed;
    if (playing) {
      audio.pause();
      return;
    }
    try {
      await audio.play();
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    }
  };

  const seek = (clientX: number, target: HTMLElement) => {
    const element = audioRef.current;
    if (!element || duration <= 0) return;
    const rect = target.getBoundingClientRect();
    const ratio = rect.width > 0 ? Math.max(0, Math.min(1, (clientX - rect.left) / rect.width)) : 0;
    const seconds = ratio * duration;
    try { element.currentTime = seconds; } catch { /* metadata not ready */ }
    setPosition(seconds);
    if (seconds >= duration * 0.9) markListened();
  };

  const changeSpeed = () => {
    const next = cycleVoiceSpeed(speed);
    setSpeed(next);
    setVoiceSpeed(next);
    if (audioRef.current) audioRef.current.playbackRate = next;
  };

  const ratio = duration > 0 ? Math.min(1, position / duration) : 0;
  const bars = Array.from({ length: 32 }, (_, index) => {
    let seed = 17;
    for (const char of message.id) seed = (seed * 31 + char.charCodeAt(0)) | 0;
    const value = Math.abs(Math.sin(seed * 0.0001 + index * 1.7));
    return 4 + value * 16;
  });

  return (
    <>
    <div className="voice-message">
      <audio
        ref={audioRef}
        preload="metadata"
        onLoadedMetadata={(e) => {
          const value = e.currentTarget.duration;
          if (Number.isFinite(value) && value > 0) setDuration(value);
        }}
        onTimeUpdate={(e) => {
          const time = e.currentTarget.currentTime || 0;
          setPosition(time);
          const total = e.currentTarget.duration || duration;
          if (total > 0 && time >= total * 0.9) markListened();
        }}
        onPlay={() => setPlaying(true)}
        onPause={() => setPlaying(false)}
        onEnded={() => {
          setPlaying(false);
          setPosition(0);
          markListened();
        }}
        onError={() => setError('Voice file could not be played.')}
      />
      <button className="voice-play" onClick={() => void toggle()} aria-label={playing ? 'Pause' : 'Play'}>
        <Icon name={playing ? 'pause' : 'play'} size={15} />
      </button>
      <div className="voice-body">
        <div className="voice-wave" aria-hidden="true">
          {bars.map((height, index) => (
            <span
              key={index}
              style={{ height: `${height}px`, opacity: index / bars.length <= ratio ? 1 : 0.45 }}
            />
          ))}
        </div>
        <div
          className="voice-track"
          onPointerDown={(e) => {
            dragging.current = true;
            e.currentTarget.setPointerCapture(e.pointerId);
            seek(e.clientX, e.currentTarget);
          }}
          onPointerMove={(e) => {
            if (dragging.current) seek(e.clientX, e.currentTarget);
          }}
          onPointerUp={(e) => {
            dragging.current = false;
            try { e.currentTarget.releasePointerCapture(e.pointerId); } catch { /* ignore */ }
            seek(e.clientX, e.currentTarget);
          }}
        >
          <div className="voice-track-fill" style={{ width: `${ratio * 100}%` }} />
        </div>
        <div className="voice-meta">
          <span>
            {position > 0
              ? `${playing ? 'Playing' : 'Paused'} ${formatDuration(position)} / ${formatDuration(duration)}`
              : formatDuration(duration)}
          </span>
          {listened && <span className="listened" title="Listened"><Icon name="check" size={13} /></span>}
          <button className="speed-button" onClick={changeSpeed} title="Playback speed">
            {speed}x
          </button>
        </div>
        {error && <div className="voice-error">{error}</div>}
      </div>
    </div>
    {transcriptBlock}
    </>
  );
}

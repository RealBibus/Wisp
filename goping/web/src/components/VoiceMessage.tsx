import { useEffect, useRef, useState } from 'react';
import type { ApiClient } from '../api';
import type { MessageDto } from '../types';
import { Icon } from './Icon';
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
}

export function VoiceMessage({ api, message }: Props) {
  const voice = parseVoice(message);
  const fallbackDuration = voice?.durationSec || 0;
  const audioRef = useRef<HTMLAudioElement>(null);
  const dragging = useRef(false);
  const [duration, setDuration] = useState(fallbackDuration);
  const [position, setPosition] = useState(0);
  const [playing, setPlaying] = useState(false);
  const [speed, setSpeed] = useState(() => getVoiceSpeed());
  const [listened, setListened] = useState(() => wasVoiceListened(message.id));
  const [error, setError] = useState('');

  useEffect(() => () => {
    audioRef.current?.pause();
  }, []);

  useEffect(() => {
    if (audioRef.current && voice) audioRef.current.src = api.mediaUrl(voice.url || '');
  }, [api, voice?.url]);

  // Одна скорость на все голосовые сообщения; изменение сразу видно всем.
  useEffect(() => {
    if (audioRef.current) audioRef.current.playbackRate = speed;
    return subscribeVoiceSpeed(setSpeed);
  }, [speed]);

  if (!voice) {
    return <span className="plain-text">{message.text}</span>;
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
              style={{ height: `${height}px`, opacity: index / bars.length <= ratio ? 1 : 0.42 }}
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
          <span>{playing ? `${formatDuration(position)} / ${formatDuration(duration)}` : formatDuration(duration)}</span>
          {listened && <span className="listened" title="Listened"><Icon name="check" size={13} /></span>}
          <button className="speed-button" onClick={changeSpeed} title="Playback speed">
            {speed}x
          </button>
        </div>
        {error && <div className="voice-error">{error}</div>}
      </div>
    </div>
  );
}

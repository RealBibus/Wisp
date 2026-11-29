import { useEffect, useRef, useState } from 'react';
import { Icon } from './Icon';

interface Props {
  maxSeconds: number;
  disabled?: boolean;
  onSend: (blob: Blob, durationSec: number) => void;
}

function pickMime(): string {
  const candidates = ['audio/webm;codecs=opus', 'audio/webm', 'audio/ogg;codecs=opus', 'audio/mp4'];
  for (const mime of candidates) {
    try { if (MediaRecorder.isTypeSupported(mime)) return mime; } catch { /* ignore */ }
  }
  return '';
}

export function VoiceRecorder({ maxSeconds, disabled, onSend }: Props) {
  const [recording, setRecording] = useState(false);
  const [seconds, setSeconds] = useState(0);
  const [bands, setBands] = useState<number[]>(Array(24).fill(0));
  const [error, setError] = useState('');

  const recorder = useRef<MediaRecorder | null>(null);
  const chunks = useRef<Blob[]>([]);
  const stream = useRef<MediaStream | null>(null);
  const audioContext = useRef<AudioContext | null>(null);
  const startedAt = useRef(0);
  const tickTimer = useRef<number | null>(null);
  const levelTimer = useRef<number | null>(null);
  const maxTimer = useRef<number | null>(null);
  const cancelled = useRef(false);
  const sendRef = useRef(onSend);
  sendRef.current = onSend;

  const clearTimers = () => {
    for (const timer of [tickTimer, levelTimer, maxTimer]) {
      if (timer.current !== null) window.clearInterval(timer.current);
      if (timer.current !== null) window.clearTimeout(timer.current);
      timer.current = null;
    }
  };

  const cleanup = async () => {
    clearTimers();
    stream.current?.getTracks().forEach((track) => track.stop());
    stream.current = null;
    if (audioContext.current) {
      try { await audioContext.current.close(); } catch { /* ignore */ }
      audioContext.current = null;
    }
    recorder.current = null;
    chunks.current = [];
    setRecording(false);
    setSeconds(0);
    setBands(Array(24).fill(0));
  };

  useEffect(() => () => {
    try { if (recorder.current?.state !== 'inactive') recorder.current?.stop(); } catch { /* ignore */ }
    void cleanup();
  }, []);

  const startLevels = () => {
    try {
      const context = new AudioContext();
      audioContext.current = context;
      const source = context.createMediaStreamSource(stream.current!);
      const analyser = context.createAnalyser();
      analyser.fftSize = 256;
      analyser.smoothingTimeConstant = 0.7;
      source.connect(analyser);
      const bins = new Uint8Array(analyser.frequencyBinCount);
      levelTimer.current = window.setInterval(() => {
        analyser.getByteFrequencyData(bins);
        const next: number[] = [];
        const usable = Math.floor(bins.length * 0.6);
        for (let i = 0; i < 24; i++) {
          const from = Math.floor(i * usable / 24);
          const to = Math.max(from + 1, Math.floor((i + 1) * usable / 24));
          let sum = 0;
          for (let j = from; j < to; j++) sum += bins[j];
          next.push(Math.min(1, (sum / (to - from) / 255) * 1.25));
        }
        setBands(next);
      }, 60);
    } catch {
      // waveform is optional
    }
  };

  const start = async () => {
    setError('');
    if (!navigator.mediaDevices?.getUserMedia || typeof MediaRecorder === 'undefined') {
      setError('Voice recording is not supported in this browser.');
      return;
    }
    try {
      cancelled.current = false;
      stream.current = await navigator.mediaDevices.getUserMedia({ audio: true });
      const mime = pickMime();
      const media = mime ? new MediaRecorder(stream.current, { mimeType: mime }) : new MediaRecorder(stream.current);
      recorder.current = media;
      chunks.current = [];
      media.ondataavailable = (event) => { if (event.data.size > 0) chunks.current.push(event.data); };
      media.onstop = () => {
        const duration = Math.max(1, Math.round((Date.now() - startedAt.current) / 1000));
        const blob = new Blob(chunks.current, { type: media.mimeType || mime || 'audio/webm' });
        void cleanup();
        if (!cancelled.current && blob.size > 0) sendRef.current(blob, duration);
      };
      media.start(250);
      startedAt.current = Date.now();
      setRecording(true);
      tickTimer.current = window.setInterval(() => {
        const value = (Date.now() - startedAt.current) / 1000;
        setSeconds(value);
      }, 100);
      maxTimer.current = window.setTimeout(() => stop(), Math.max(1, maxSeconds) * 1000);
      startLevels();
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
      void cleanup();
    }
  };

  const stop = () => {
    try { if (recorder.current && recorder.current.state !== 'inactive') recorder.current.stop(); } catch { /* ignore */ }
  };

  const cancel = () => {
    cancelled.current = true;
    stop();
  };

  return (
    <div className="voice-recorder">
      {recording && (
        <div className="record-wave" aria-hidden="true">
          {bands.map((value, index) => (
            <span key={index} style={{ height: `${4 + value * 24}px` }} />
          ))}
        </div>
      )}
      {recording && <span className="record-time">{Math.floor(seconds / 60)}:{String(Math.floor(seconds % 60)).padStart(2, '0')}</span>}
      {recording ? (
        <>
          <button className="record-stop" onClick={stop} title="Send voice message">
            <Icon name="send" size={14} /> Send
          </button>
          <button className="record-cancel" onClick={cancel} title="Cancel recording"><Icon name="close" size={16} /></button>
        </>
      ) : (
        <button className="record-start" disabled={disabled} onClick={() => void start()} title="Record voice message">
          <Icon name="mic" size={19} />
        </button>
      )}
      {error && <span className="voice-error">{error}</span>}
    </div>
  );
}

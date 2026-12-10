import { useEffect, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import type { ChangeEvent, MouseEvent as ReactMouseEvent, PointerEvent as ReactPointerEvent, RefObject } from 'react';
import { Glyph } from '../ui/Icon';

interface Props {
  maxSeconds: number;
  disabled?: boolean;

  panelSlot?: RefObject<HTMLDivElement | null>;
  onSend: (blob: Blob, durationSec: number) => void;
  onAttachFile?: (file: File) => void;
}






interface PressState {
  active: boolean;
  at: number;
  released: boolean;
  send: boolean;
}

function pickMime(): string {
  const candidates = ['audio/webm;codecs=opus', 'audio/webm', 'audio/ogg;codecs=opus', 'audio/mp4'];
  for (const mime of candidates) {
    try { if (MediaRecorder.isTypeSupported(mime)) return mime; } catch {   }
  }
  return '';
}

export function VoiceRecorder({ maxSeconds, disabled, panelSlot, onSend, onAttachFile }: Props) {
  const [recording, setRecording] = useState(false);
  const [seconds, setSeconds] = useState(0);
  const [bands, setBands] = useState<number[]>(Array(28).fill(0));
  const [error, setError] = useState('');
  const [menuOpen, setMenuOpen] = useState(false);

  const recorder = useRef<MediaRecorder | null>(null);
  const chunks = useRef<Blob[]>([]);
  const stream = useRef<MediaStream | null>(null);
  const audioContext = useRef<AudioContext | null>(null);
  const startedAt = useRef(0);
  const tickTimer = useRef<number | null>(null);
  const levelTimer = useRef<number | null>(null);
  const maxTimer = useRef<number | null>(null);
  const cancelled = useRef(false);
  const errorTimer = useRef<number | null>(null);
  const press = useRef<PressState>({ active: false, at: 0, released: false, send: false });
  const fileInput = useRef<HTMLInputElement | null>(null);
  const holder = useRef<HTMLDivElement | null>(null);
  const sendRef = useRef(onSend);
  sendRef.current = onSend;

  const clearTimers = () => {
    for (const timer of [tickTimer, levelTimer, maxTimer]) {
      if (timer.current !== null) window.clearInterval(timer.current);
      if (timer.current !== null) window.clearTimeout(timer.current);
      timer.current = null;
    }
  };


  const showError = (message: string) => {
    setError(message);
    if (errorTimer.current !== null) window.clearTimeout(errorTimer.current);
    errorTimer.current = window.setTimeout(() => setError(''), 4000);
  };

  const cleanup = async () => {
    clearTimers();
    stream.current?.getTracks().forEach((track) => track.stop());
    stream.current = null;
    if (audioContext.current) {
      try { await audioContext.current.close(); } catch {   }
      audioContext.current = null;
    }
    recorder.current = null;
    chunks.current = [];
    setRecording(false);
    setSeconds(0);
    setBands(Array(28).fill(0));
  };

  useEffect(() => () => {
    try { if (recorder.current?.state !== 'inactive') recorder.current?.stop(); } catch {   }
    if (errorTimer.current !== null) window.clearTimeout(errorTimer.current);
    void cleanup();
  }, []);

  useEffect(() => {
    if (!menuOpen) return;
    const close = (event: PointerEvent) => {
      if (!holder.current?.contains(event.target as Node)) setMenuOpen(false);
    };
    document.addEventListener('pointerdown', close);
    return () => document.removeEventListener('pointerdown', close);
  }, [menuOpen]);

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
        for (let i = 0; i < 28; i++) {
          const from = Math.floor(i * usable / 28);
          const to = Math.max(from + 1, Math.floor((i + 1) * usable / 28));
          let sum = 0;
          for (let j = from; j < to; j++) sum += bins[j];
          next.push(Math.min(1, (sum / (to - from) / 255) * 1.25));
        }
        setBands(next);
      }, 60);
    } catch {

    }
  };

  const start = async () => {
    setError('');
    if (!navigator.mediaDevices?.getUserMedia || typeof MediaRecorder === 'undefined') {
      showError('Voice recording is not supported in this browser.');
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
        if (cancelled.current) return;


        if (blob.size < 200) {
          showError('Too short — hold the mic button to record.');
          return;
        }
        sendRef.current(blob, duration);
      };
      media.start(250);
      startedAt.current = Date.now();
      setRecording(true);
      tickTimer.current = window.setInterval(() => {
        setSeconds((Date.now() - startedAt.current) / 1000);
      }, 100);
      maxTimer.current = window.setTimeout(() => stop(), Math.max(1, maxSeconds) * 1000);
      startLevels();




      if (press.current.released) cancel();
    } catch (e) {
      showError(e instanceof Error ? e.message : String(e));
      void cleanup();
    }
  };

  const stop = () => {
    try { if (recorder.current && recorder.current.state !== 'inactive') recorder.current.stop(); } catch {   }
  };

  const cancel = () => {
    cancelled.current = true;
    stop();
  };





  const release = (send: boolean) => {
    press.current.active = false;
    press.current.released = true;
    press.current.send = send;
    if (!recorder.current || recorder.current.state === 'inactive') return;
    if (send) stop();
    else cancel();
  };



  useEffect(() => {
    if (!recording) return;
    const onUp = (event: PointerEvent) => {
      const target = event.target as HTMLElement | null;

      if (target?.closest('.voice-cancel-button, .voice-stop-button')) return;
      release(true);
    };
    const onCancel = () => release(false);
    window.addEventListener('pointerup', onUp);
    window.addEventListener('pointercancel', onCancel);
    return () => {
      window.removeEventListener('pointerup', onUp);
      window.removeEventListener('pointercancel', onCancel);
    };
  }, [recording]);

  const onPointerDown = (event: ReactPointerEvent<HTMLButtonElement>) => {
    if (disabled || recording || event.button !== 0) return;
    event.currentTarget.setPointerCapture(event.pointerId);
    press.current = { active: true, at: Date.now(), released: false, send: false };
    void start();
  };

  const onPointerUp = (event: ReactPointerEvent<HTMLButtonElement>) => {
    if (!press.current.active) return;
    try { event.currentTarget.releasePointerCapture(event.pointerId); } catch {   }
    release(true);
  };

  const onPointerCancel = () => {
    if (!press.current.active) return;
    release(false);
  };

  const onContextMenu = (event: ReactMouseEvent) => {
    if (!onAttachFile) return;
    event.preventDefault();
    setMenuOpen((value) => !value);
  };

  const onFilePicked = (event: ChangeEvent<HTMLInputElement>) => {
    const file = event.target.files?.[0];
    if (file) onAttachFile?.(file);
    event.target.value = '';
    setMenuOpen(false);
  };




  const panel = recording ? (
    <div className="wpf-voice-panel">
      <span className="recording-dot" />
      <span className="recording-time">{Math.floor(seconds / 60)}:{String(Math.floor(seconds % 60)).padStart(2, '0')}</span>
      <span className="recording-wave">
        {bands.map((value, index) => (
          <span key={index} style={{ height: `${4 + value * 20}px` }} />
        ))}
      </span>
      <span className="recording-hint">Release to send</span>
      <span className="recording-actions">
        <button className="wpf-composer-icon voice-cancel-button" onClick={cancel} title="Cancel recording">
          <Glyph code="\uE711" size={14} />
        </button>
        <button className="wpf-composer-icon voice-stop-button" onClick={stop} title="Stop and send">
          <Glyph code="\uE73E" size={15} />
        </button>
      </span>
    </div>
  ) : null;

  return (
    <>
      {panel && (panelSlot?.current ? createPortal(panel, panelSlot.current) : panel)}
      <div className="wpf-voice-recorder vrec-holder" ref={holder}>
        <button
          className="wpf-composer-icon voice-record-button"
          disabled={disabled}
          onPointerDown={onPointerDown}
          onPointerUp={onPointerUp}
          onPointerCancel={onPointerCancel}
          onContextMenu={onContextMenu}
          title="Hold to record a voice message"
        >
          <Glyph code="\uE720" size={16} />
        </button>
        {menuOpen && onAttachFile && (
          <div className="wpf-attach-menu vrec-menu">
            <button onClick={() => { setMenuOpen(false); fileInput.current?.click(); }}>
              <Glyph code={'\uE8D6'} size={16} /> Attach audio file
            </button>
          </div>
        )}
        <input ref={fileInput} type="file" hidden accept="audio/*" onChange={onFilePicked} />
        {!recording && error && <span className="voice-error">{error}</span>}
      </div>
    </>
  );
}

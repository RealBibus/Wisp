import { useEffect, useRef, useState } from 'react';
import { downloadFile, formatDuration } from '../../utils/utils';
import { Glyph } from '../ui/Icon';

interface Props {
  url: string;
  fileName: string;
  kind: string;
  onClose: () => void;
}

export function MediaPreview({ url, fileName, kind, onClose }: Props) {
  const videoRef = useRef<HTMLVideoElement>(null);
  const [error, setError] = useState('');
  const [status, setStatus] = useState('');
  const [playing, setPlaying] = useState(false);
  const [loading, setLoading] = useState(kind === 'video');
  const [position, setPosition] = useState(0);
  const [duration, setDuration] = useState(0);
  const [volume, setVolume] = useState(1);
  const [rate, setRate] = useState(1);
  const [loop, setLoop] = useState(false);
  const [menu, setMenu] = useState<{ x: number; y: number } | null>(null);

  useEffect(() => {
    const onKey = (event: KeyboardEvent) => { if (event.key === 'Escape') onClose(); };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [onClose]);

  useEffect(() => {
    if (!menu) return;
    const close = () => setMenu(null);
    window.addEventListener('mousedown', close);
    return () => window.removeEventListener('mousedown', close);
  }, [menu]);

  const save = async () => {
    setStatus(`Downloading ${fileName}`);
    try {
      await downloadFile(url, fileName);
      setStatus(`Saved to ${fileName}`);
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
      setStatus('');
    }
  };

  const toggle = () => {
    const video = videoRef.current;
    if (!video) return;
    if (video.paused) void video.play();
    else video.pause();
  };

  const seek = (value: number) => {
    const video = videoRef.current;
    if (!video || !Number.isFinite(video.duration)) return;
    video.currentTime = (value / 1000) * video.duration;
    setPosition(video.currentTime);
  };

  const speeds = [0.75, 1, 1.25, 1.5, 2];
  const changeSpeed = () => {
    const next = speeds[(speeds.indexOf(rate) + 1) % speeds.length];
    setRate(next);
    if (videoRef.current) videoRef.current.playbackRate = next;
  };

  return (
    <div className="preview-backdrop">
      <div className="media-preview">
        <div className="preview-top">
          <div className="preview-copy">
            <div className="preview-name">{fileName}</div>
            <div className="preview-status">{status || `Preview · ${kind}`}</div>
          </div>
          <div className="preview-top-actions">
            <button className="wpf-title-button preview-close" title="Close preview" onClick={onClose}>
              <Glyph code={'\uE8BB'} size={14} />
            </button>
          </div>
        </div>

        <div className="preview-stage">
          {kind === 'video' ? (
            <video
              ref={videoRef}
              src={url}
              autoPlay
              loop={loop}
              onContextMenu={(e) => {
                e.preventDefault();
                setMenu({ x: e.clientX, y: e.clientY });
              }}
              onPlay={() => setPlaying(true)}
              onPause={() => setPlaying(false)}
              onWaiting={() => setLoading(true)}
              onCanPlay={() => setLoading(false)}
              onLoadedData={() => setLoading(false)}
              onLoadedMetadata={(e) => setDuration(e.currentTarget.duration || 0)}
              onTimeUpdate={(e) => setPosition(e.currentTarget.currentTime || 0)}
            />
          ) : (
            <img src={url} alt={fileName} onLoad={() => setLoading(false)} />
          )}
          {loading && (
            <div className="preview-loading">
              <Glyph code={'\uE72C'} size={34} className="spin" />
            </div>
          )}
          {error && <div className="preview-error">{error}</div>}
        </div>

        {kind === 'video' && (
          <div className="preview-controls">
            <button className="preview-play" title={playing ? 'Pause' : 'Play'} onClick={toggle}>
              <Glyph code={playing ? '\u2759\u2759' : '\u25B6'} size={12} />
            </button>
            <span className="preview-position">{formatDuration(position)}</span>
            <input
              className="preview-seek"
              type="range"
              min={0}
              max={1000}
              value={duration > 0 ? Math.round(position / duration * 1000) : 0}
              onChange={(e) => seek(Number(e.target.value))}
            />
            <span className="preview-duration">{formatDuration(duration)}</span>
            <span className="preview-volume-label">Volume</span>
            <input
              className="preview-volume"
              type="range"
              min={0}
              max={1}
              step={0.01}
              value={volume}
              onChange={(e) => {
                const value = Number(e.target.value);
                setVolume(value);
                if (videoRef.current) videoRef.current.volume = value;
              }}
            />
          </div>
        )}

        <div className="preview-actions">
          <button className="wpf-primary" onClick={() => void save()}>Save as…</button>
        </div>

        {kind === 'video' && (
          <button className="preview-speed-chip" title="Playback speed" onClick={changeSpeed}>{rate}×</button>
        )}

        {menu && (
          <div
            className="preview-ctx"
            style={{ left: menu.x, top: menu.y }}
            onMouseDown={(e) => e.stopPropagation()}
          >
            {speeds.map((value) => (
              <button
                key={value}
                className="preview-ctx-row"
                onClick={() => {
                  setRate(value);
                  if (videoRef.current) videoRef.current.playbackRate = value;
                  setMenu(null);
                }}
              >
                <span>{value}×</span>
                {value === rate && <span className="preview-ctx-check">✓</span>}
              </button>
            ))}
            <div className="preview-ctx-sep" />
            <button
              className="preview-ctx-row"
              onClick={() => { setLoop((value) => !value); setMenu(null); }}
            >
              <span>Loop</span>
              <span className="preview-ctx-loop">{loop ? 'On' : 'Off'}</span>
            </button>
          </div>
        )}
      </div>
    </div>
  );
}

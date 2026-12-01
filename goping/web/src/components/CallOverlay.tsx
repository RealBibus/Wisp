import { useEffect, useRef, useState } from 'react';
import type { CallState, CallStats, ScreenShareOptions } from '../calls';
import { formatDuration } from '../utils';
import { Glyph } from './Icon';

interface Props {
  state: CallState;
  localStream: MediaStream | null;
  remoteStream: MediaStream | null;
  peerName: string;
  peerAvatarUrl?: string | null;
  stats: CallStats | null;
  onAccept: () => void;
  onReject: () => void;
  onEnd: () => void;
  onToggleMute: () => void;
  onToggleDeafen: () => void;
  onShare: (options: ScreenShareOptions) => void;
  onShareStop: () => void;
}

const QUALITIES = ['Standard (960p)', 'High (1280p)', 'HD (1600p)', 'Full HD (1920p)'];
const QUALITY_TAGS: Record<string, string> = {
  'Standard (960p)': 'Standard',
  'High (1280p)': 'High',
  'HD (1600p)': 'HD',
  'Full HD (1920p)': 'FullHD',
};

export function CallOverlay(props: Props) {
  const remoteRef = useRef<HTMLVideoElement>(null);
  const [elapsed, setElapsed] = useState(0);
  const [volumeOpen, setVolumeOpen] = useState(false);
  const [shareOpen, setShareOpen] = useState(false);
  const [remoteVolume, setRemoteVolume] = useState(100);
  const [quality, setQuality] = useState('HD (1600p)');
  const [fps, setFps] = useState(30);

  useEffect(() => {
    if (remoteRef.current) remoteRef.current.srcObject = props.remoteStream;
  }, [props.remoteStream]);
  useEffect(() => {
    if (remoteRef.current) remoteRef.current.volume = Math.min(1, remoteVolume / 100);
  }, [remoteVolume, props.remoteStream]);
  useEffect(() => {
    if (props.state.phase !== 'active') {
      setElapsed(0);
      return;
    }
    const started = Date.now();
    const timer = window.setInterval(() => {
      setElapsed(Math.floor((Date.now() - started) / 1000));
    }, 1000);
    return () => window.clearInterval(timer);
  }, [props.state.phase]);

  if (props.state.phase === 'idle') return null;

  const incoming = props.state.phase === 'incoming';
  const status = incoming ? 'Incoming voice call'
    : props.state.phase === 'outgoing' ? 'Calling…'
      : props.state.phase === 'connecting' ? 'Connecting…'
        : elapsed > 0 ? formatDuration(elapsed) : 'In call';

  const history = props.stats?.history?.length
    ? props.stats.history.map((item) => `j ${item.jitter.toFixed(1)}ms | rtt ${item.rtt === undefined ? '   — ' : `${item.rtt}ms`}`).join('\n')
    : '—';

  return (
    <div className="call-overlay">
      <div className="call-video-layer">
        <video ref={remoteRef} className="call-remote-video" autoPlay playsInline />
      </div>

      <div className="call-stage">
        <button
          className="call-peer-center"
          title="Click to adjust volume"
          onClick={() => setVolumeOpen((value) => !value)}
        >
          <div className="call-avatar-ring">
            <div className="call-avatar">{props.peerAvatarUrl ? <img src={props.peerAvatarUrl} alt="" /> : <Glyph code="\uE77B" size={56} />}</div>
          </div>
          <div className="call-peer-name">{props.peerName || 'GoPing call'}</div>
          <div className="call-status">{status}</div>
          {props.state.error && <div className="call-peer-state">{props.state.error}</div>}
        </button>

        {props.stats && (
          <div className="call-stats-panel">
            <div className="call-stats-title">Call stats</div>
            <div>{props.stats.rttMs === undefined ? 'Ping: —' : `Ping: ${props.stats.rttMs} ms`}</div>
            <div>{props.stats.jitterMs === undefined ? 'Jitter: —' : `Jitter: ${props.stats.jitterMs.toFixed(1)} ms`}</div>
            <div>Packets lost: {props.stats.packetsLost ?? '—'} / {props.stats.packetsReceived ?? '—'}</div>
            <div className="call-stats-heading">Jitter / RTT (recent)</div>
            <div className="call-stats-history">{history}</div>
          </div>
        )}

        {volumeOpen && (
          <div className="call-popup call-volume-popup">
            <div className="call-popup-title"><Glyph code="\uE767" size={14} /><b>Participant volume</b></div>
            <div className="call-popup-slider-row">
              <input
                type="range"
                min={0}
                max={400}
                step={1}
                value={remoteVolume}
                onChange={(event) => setRemoteVolume(Number(event.target.value))}
              />
              <span>{remoteVolume}%</span>
            </div>
            <div className="call-popup-hint">0% - 400%</div>
          </div>
        )}

        <div className="call-local-indicator">
          <div className="call-local-avatar"><Glyph code="\uE720" size={13} /></div>
          <div><b>You</b><small>Microphone</small></div>
        </div>
      </div>

      <div className="call-actions">
        {incoming ? (
          <div className="call-incoming-actions">
            <button className="call-button accept" title="Answer" onClick={props.onAccept}>
              <Glyph code="\uE717" size={24} />
            </button>
            <button className="call-button reject" title="Decline" onClick={props.onReject}>
              <Glyph code="\uE717" size={24} />
            </button>
          </div>
        ) : (
          <div className="call-active-actions">
            <button
              className="call-button"
              title="Participant volume"
              onClick={() => setVolumeOpen((value) => !value)}
            >
              <Glyph code="\uE767" size={20} />
            </button>
            <button
              className={`call-button ${props.state.muted ? 'active' : ''}`}
              title={props.state.muted ? 'Unmute' : 'Mute'}
              onClick={props.onToggleMute}
            >
              <Glyph code="\uE720" size={20} />
            </button>
            <button
              className={`call-button ${props.state.deafened ? 'active' : ''}`}
              title={props.state.deafened ? 'Undeafen' : 'Deafen'}
              onClick={props.onToggleDeafen}
            >
              <Glyph code="\uE7F6" size={20} />
            </button>
            <button
              className={`call-button ${props.state.screenSharing ? 'sharing' : ''}`}
              title="Share screen"
              onClick={() => setShareOpen((value) => !value)}
            >
              <Glyph code="\uEBC6" size={20} />
            </button>
            <button className="call-button end" title="End call" onClick={props.onEnd}>
              <Glyph code="\uE717" size={24} />
            </button>
          </div>
        )}
      </div>

      {shareOpen && (
        <div className="call-popup call-share-popup">
          <div className="call-share-title">Screen share</div>
          <div className="call-popup-label">Quality</div>
          <select
            className="wpf-select"
            value={quality}
            onChange={(event) => setQuality(event.target.value)}
          >
            {QUALITIES.map((item) => <option key={item}>{item}</option>)}
          </select>
          <div className="call-popup-slider-row">
            <span>FPS</span><b>{fps} FPS</b>
          </div>
          <input
            className="call-share-fps"
            type="range"
            min={30}
            max={60}
            step={5}
            value={fps}
            onChange={(event) => setFps(Number(event.target.value))}
          />
          <div className="call-share-actions">
            {props.state.screenSharing && (
              <button className="wpf-secondary call-share-stop" onClick={() => { props.onShareStop(); setShareOpen(false); }}>
                Stop sharing
              </button>
            )}
            <button className="call-share-start" onClick={() => {
              props.onShare({ quality: QUALITY_TAGS[quality], fps });
              setShareOpen(false);
            }}>
              {props.state.screenSharing ? 'New screen' : 'Choose screen'}
            </button>
          </div>
        </div>
      )}

      <div className="call-footer">Short connection drops recover silently.</div>
    </div>
  );
}

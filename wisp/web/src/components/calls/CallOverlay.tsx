import { useEffect, useRef, useState } from 'react';
import type { CallState, CallStats, ScreenShareOptions } from '../../calls/calls';
import { VOICEPAD_SOUNDS } from '../../calls/calls';
import { formatDuration } from '../../utils/utils';
import { Glyph } from '../ui/Icon';

interface Props {
  state: CallState;
  localStream: MediaStream | null;
  remoteStream: MediaStream | null;
  screenStream?: MediaStream | null;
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
  onPlaySound?: (sound: string) => void;
}

const QUALITIES = ['720p', '1080p', '1440p'];
const FPS_OPTIONS = [15, 30, 60];

export function CallOverlay(props: Props) {
  const remoteRef = useRef<HTMLVideoElement>(null);
  const previewRef = useRef<HTMLVideoElement>(null);
  const [elapsed, setElapsed] = useState(0);
  const [volumeOpen, setVolumeOpen] = useState(false);
  const [soundOpen, setSoundOpen] = useState(false);
  const [shareOpen, setShareOpen] = useState(false);
  const [remoteVolume, setRemoteVolume] = useState(100);
  const [quality, setQuality] = useState('1080p');
  const [fps, setFps] = useState(30);
  const [showCursor, setShowCursor] = useState(true);
  const [shareAtOpen, setShareAtOpen] = useState<{ quality: string; fps: number; cursor: boolean } | null>(null);
  const [speaking, setSpeaking] = useState(false);

  useEffect(() => {
    if (remoteRef.current) remoteRef.current.srcObject = props.remoteStream;
  }, [props.remoteStream]);
  useEffect(() => {
    if (previewRef.current) previewRef.current.srcObject = props.screenStream ?? null;
  }, [props.screenStream]);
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



  useEffect(() => {
    const stream = props.remoteStream;
    if (!stream || props.state.phase !== 'active') {
      setSpeaking(false);
      return;
    }
    let ctx: AudioContext | null = null;
    let raf = 0;
    try {
      const AudioCtx = window.AudioContext ?? (window as unknown as { webkitAudioContext?: typeof AudioContext }).webkitAudioContext;
      if (!AudioCtx) return;
      ctx = new AudioCtx();
      const source = ctx.createMediaStreamSource(stream);
      const analyser = ctx.createAnalyser();
      analyser.fftSize = 512;
      source.connect(analyser);
      const data = new Uint8Array(analyser.frequencyBinCount);
      const tick = () => {
        analyser.getByteFrequencyData(data);
        let sum = 0;
        for (const value of data) sum += value;
        setSpeaking(sum / data.length > 6);
        raf = window.requestAnimationFrame(tick);
      };
      tick();
    } catch {

    }
    return () => {
      if (raf) window.cancelAnimationFrame(raf);
      void ctx?.close();
      setSpeaking(false);
    };
  }, [props.remoteStream, props.state.phase]);

  if (props.state.phase === 'idle') return null;

  const incoming = props.state.phase === 'incoming';
  const remoteSharing = !!props.remoteStream?.getVideoTracks?.().some((track) => track.readyState === 'live');
  const status = incoming ? 'Incoming voice call'
    : props.state.phase === 'outgoing' ? 'Calling…'
      : props.state.phase === 'connecting' ? 'Connecting…'
        : props.state.phase === 'ended' ? ''
          : elapsed > 0 ? formatDuration(elapsed) : 'In call';

  const shareDirty = !!shareAtOpen && (quality !== shareAtOpen.quality || fps !== shareAtOpen.fps || showCursor !== shareAtOpen.cursor);

  const openShare = () => {
    setShareAtOpen({ quality, fps, cursor: showCursor });
    setShareOpen(true);
  };

  return (
    <div className="call-overlay">
      <div className="call-video-layer">
        <video ref={remoteRef} className="call-remote-video" autoPlay playsInline />
      </div>

      {remoteSharing && props.state.phase === 'active' && (
        <div className="call-remote-screen-header">
          <b>{props.peerName || 'Wisp call'}</b>
          <span className="call-sep">·</span>
          <b>{elapsed > 0 ? formatDuration(elapsed) : 'In call'}</b>
          <span className="call-sep">·</span>
          <span className="call-muted-label">shared screen</span>
        </div>
      )}

      {!remoteSharing && (
        <div className="call-stage">
          <button
            className="call-peer-center"
            title="Click to adjust volume"
            onClick={() => setVolumeOpen((value) => !value)}
          >
            <div className={`call-avatar-ring ${speaking ? 'speaking' : ''}`}>
              <div className="call-avatar">{props.peerAvatarUrl ? <img src={props.peerAvatarUrl} alt="" /> : <Glyph code={"\uE77B"} size={56} />}</div>
            </div>
            <div className="call-peer-name">{props.peerName || 'Wisp call'}</div>
            <div className="call-status">{status}</div>
            {props.state.error && <div className="call-peer-state">{props.state.error}</div>}
          </button>
        </div>
      )}

      {volumeOpen && (
        <div className="call-popup call-volume-popup">
          <div className="call-popup-title-row">
            <div className="call-popup-title"><Glyph code={"\uE767"} size={14} /><b>Participant volume</b></div>
            <button className="call-popup-close" onClick={() => setVolumeOpen(false)}><Glyph code={"\uE8BB"} size={10} /></button>
          </div>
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

      { }
      {props.state.screenSharing && props.screenStream && (
        <button className="call-share-chip" onClick={() => setShareOpen((value) => !value)} title="Screen share settings">
          <video ref={previewRef} className="call-share-chip-video" autoPlay muted playsInline />
          <span className="call-share-chip-badge">You</span>
        </button>
      )}

      { }
      <div className="call-mic-chip">
        <span className="call-mic-chip-icon">
          <Glyph code={"\uE720"} size={14} />
        </span>
        <span className="call-mic-chip-copy"><b>You</b><small>Microphone</small></span>
      </div>

      <div className="call-actions">
        {incoming ? (
          <div className="call-incoming-actions">
            <button className="call-button accept" title="Answer" onClick={props.onAccept}>
              <Glyph code={"\uE717"} size={24} />
            </button>
            <button className="call-button reject" title="Decline" onClick={props.onReject}>
              <Glyph code={"\uE717"} size={24} />
            </button>
          </div>
        ) : props.state.phase === 'ended' ? null : (
          <div className="call-active-actions">
            <button
              className={`call-button ${props.state.muted ? 'danger-active' : ''}`}
              title={props.state.muted ? 'Unmute' : 'Mute'}
              onClick={props.onToggleMute}
            >
              <Glyph code={"\uE720"} size={20} />
            </button>
            <button
              className={`call-button ${props.state.deafened ? 'danger-active' : ''}`}
              title={props.state.deafened ? 'Undeafen' : 'Deafen'}
              onClick={props.onToggleDeafen}
            >
              <Glyph code={"\uE7F6"} size={20} />
            </button>
            <button
              className={`call-button ${props.state.screenSharing ? 'sharing' : ''}`}
              title={props.state.screenSharing ? 'Stop sharing' : 'Share screen'}
              onClick={() => props.state.screenSharing ? props.onShareStop() : setShareOpen((value) => !value)}
            >
              <Glyph code={props.state.screenSharing ? "\uE74D" : "\uEBC6"} size={20} />
            </button>
            <button
              className={`call-button ${soundOpen ? 'sharing' : ''}`}
              title="Soundboard"
              onClick={() => setSoundOpen((value) => !value)}
            >
              <Glyph code={"\uEC4F"} size={20} />
            </button>
            <button className="call-button end" title="End call" onClick={props.onEnd}>
              <Glyph code={"\uE717"} size={24} />
            </button>
          </div>
        )}
      </div>

      {shareOpen && (


        <div className="call-popup call-share-popup">
          <div className="call-popup-title-row">
            <div className="call-share-title">Screen share settings</div>
            <button className="call-popup-close" onClick={() => setShareOpen(false)}><Glyph code={"\uE8BB"} size={10} /></button>
          </div>
          <div className="call-share-row">
            <span>Resolution</span>
            <select
              className="wpf-select"
              value={quality}
              onChange={(event) => setQuality(event.target.value)}
            >
              {QUALITIES.map((item) => <option key={item}>{item}</option>)}
            </select>
          </div>
          <div className="call-share-row">
            <span>FPS</span>
            <select
              className="wpf-select"
              value={fps}
              onChange={(event) => setFps(Number(event.target.value))}
            >
              {FPS_OPTIONS.map((item) => <option key={item} value={item}>{item}</option>)}
            </select>
          </div>
          <label className="call-share-cursor">
            <input type="checkbox" checked={showCursor} onChange={(e) => setShowCursor(e.target.checked)} /> Show cursor
          </label>
          <p className="call-share-hint">The browser may ignore this switch during capture.</p>
          <button
            className="wpf-primary call-share-btn"
            disabled={props.state.screenSharing && !shareDirty}
            onClick={() => {
              props.onShare({ quality, fps, showCursor });
              setShareOpen(false);
            }}
          >Refresh</button>
          <button className="wpf-secondary call-share-btn" onClick={() => { setShareOpen(false); props.onShare({ quality, fps, showCursor }); }}>
            {props.state.screenSharing ? 'Change source' : 'Choose screen'}
          </button>
        </div>
      )}

      {soundOpen && (
        <div className="call-popup call-share-popup">
          <div className="call-popup-title-row">
            <div className="call-share-title">Soundboard</div>
            <button className="call-popup-close" onClick={() => setSoundOpen(false)}><Glyph code={"\uE8BB"} size={10} /></button>
          </div>
          <div style={{ display: 'flex', gap: 8 }}>
            {VOICEPAD_SOUNDS.map((sound) => (
              <button
                key={sound.id}
                className="wpf-secondary"
                style={{ width: 96, height: 84, display: 'flex', flexDirection: 'column', alignItems: 'center', justifyContent: 'center', gap: 4, cursor: 'pointer' }}
                onClick={() => {
                  props.onPlaySound?.(sound.id);
                }}
              >
                <span style={{ fontSize: 22 }}>{sound.emoji}</span>
                <span style={{ fontSize: 11, opacity: 0.7 }}>{sound.title}</span>
              </button>
            ))}
          </div>
        </div>
      )}
    </div>
  );
}

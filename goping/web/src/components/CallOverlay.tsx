import { useEffect, useRef } from 'react';
import type { CallState } from '../calls';
import { Icon } from './Icon';

interface Props {
  state: CallState;
  localStream: MediaStream | null;
  remoteStream: MediaStream | null;
  peerName: string;
  onAccept: () => void;
  onReject: () => void;
  onEnd: () => void;
  onToggleMute: () => void;
  onToggleDeafen: () => void;
  onToggleScreen: () => void;
}

export function CallOverlay(props: Props) {
  const remoteRef = useRef<HTMLVideoElement>(null);
  const localRef = useRef<HTMLVideoElement>(null);

  useEffect(() => {
    if (remoteRef.current) remoteRef.current.srcObject = props.remoteStream;
  }, [props.remoteStream]);
  useEffect(() => {
    if (localRef.current) localRef.current.srcObject = props.localStream;
  }, [props.localStream]);

  if (props.state.phase === 'idle') return null;

  return (
    <div className="call-overlay">
      <div className="call-card">
        <h2>{props.peerName || 'GoPing call'}</h2>
        <p className="call-status">{props.state.phase === 'incoming'
          ? 'Incoming call'
          : props.state.phase === 'outgoing'
            ? 'Calling…'
            : props.state.phase === 'connecting'
              ? 'Connecting…'
              : 'In call'}</p>
        {props.state.error && <div className="error-box">{props.state.error}</div>}
        <div className="call-videos">
          <video ref={remoteRef} autoPlay playsInline />
          {props.state.withVideo && (
            <video ref={localRef} autoPlay playsInline muted className="local-video" />
          )}
        </div>
        <div className="call-controls">
          {props.state.phase === 'incoming' ? (
            <>
              <button className="primary" onClick={props.onAccept}><Icon name="check" size={16} /> Accept</button>
              <button className="danger" onClick={props.onReject}><Icon name="phoneOff" size={16} /> Decline</button>
            </>
          ) : (
            <>
              <button className={props.state.muted ? 'active' : ''} onClick={props.onToggleMute}>
                <Icon name={props.state.muted ? 'micOff' : 'mic'} size={16} />
                {props.state.muted ? 'Unmute' : 'Mute'}
              </button>
              <button className={props.state.deafened ? 'active' : ''} onClick={props.onToggleDeafen}>
                <Icon name={props.state.deafened ? 'volumeOff' : 'volume'} size={16} />
                {props.state.deafened ? 'Undeafen' : 'Deafen'}
              </button>
              <button className={props.state.screenSharing ? 'active' : ''} onClick={() => void props.onToggleScreen()}>
                <Icon name="screen" size={16} />
                {props.state.screenSharing ? 'Stop share' : 'Share screen'}
              </button>
              <button className="danger" onClick={props.onEnd}><Icon name="phoneOff" size={16} /> Hang up</button>
            </>
          )}
        </div>
      </div>
    </div>
  );
}

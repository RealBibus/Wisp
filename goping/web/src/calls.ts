import type { WsEvent } from './types';

export type CallPhase = 'idle' | 'incoming' | 'outgoing' | 'connecting' | 'active' | 'ended';

export interface CallStats {
  rttMs?: number;
  jitterMs?: number;
  packetsLost?: number;
  packetsReceived?: number;
  history: Array<{ jitter: number; rtt?: number }>;
}

export interface ScreenShareOptions {
  quality: string;
  fps: number;
  showCursor?: boolean;
}

export interface CallState {
  phase: CallPhase;
  callId?: string;
  chatId?: string;
  peerId?: string;
  withVideo: boolean;
  muted: boolean;
  deafened: boolean;
  screenSharing: boolean;
  error?: string;
}

type SendFn = (payload: Record<string, unknown>) => void;
type RtcConfigFn = () => Promise<RTCIceServer[]>;

/** The server requires a UUID; keep the fallback UUID-shaped as well. */
function newCallId(): string {
  const cryptoApi = globalThis.crypto as Crypto | undefined;
  if (cryptoApi?.randomUUID) return cryptoApi.randomUUID();
  return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, (ch) => {
    const r = Math.floor(Math.random() * 16);
    return (ch === 'x' ? r : (r & 3) | 8).toString(16);
  });
}

function asData(value: unknown): unknown {
  if (typeof value !== 'string') return value;
  try {
    return JSON.parse(value) as unknown;
  } catch {
    return null;
  }
}

export class CallManager {
  private send: SendFn;
  private rtcConfig: RtcConfigFn;
  private onChange: (state: CallState) => void;
  private onLocal: (stream: MediaStream | null) => void;
  private onRemote: (stream: MediaStream | null) => void;
  private log: (message: string) => void;
  private onStats?: (stats: CallStats) => void;

  private pc: RTCPeerConnection | null = null;
  private statsTimer: number | null = null;
  private statsHistory: Array<{ jitter: number; rtt?: number }> = [];
  private ringTimer: number | null = null;
  /** Отложенный возврат в idle после фазы ended — даём дочитать ошибку. */
  private endedTimer: number | null = null;
  private pcPromise: Promise<RTCPeerConnection> | null = null;
  private localStream: MediaStream | null = null;
  private displayStream: MediaStream | null = null;

  /** The live screen-share stream for the local preview chip. */
  get screenStream(): MediaStream | null {
    return this.displayStream;
  }
  private cameraTrack: MediaStreamTrack | null = null;
  private acceptSent = false;
  private pendingIce: RTCIceCandidateInit[] = [];
  private pendingRemote: { kind: 'offer' | 'renegotiate'; data: RTCSessionDescriptionInit } | null = null;
  private state: CallState = {
    phase: 'idle', withVideo: false, muted: false, deafened: false, screenSharing: false,
  };

  constructor(
    send: SendFn,
    rtcConfig: RtcConfigFn,
    onChange: (state: CallState) => void,
    onLocal: (stream: MediaStream | null) => void,
    onRemote: (stream: MediaStream | null) => void,
    log: (message: string) => void = () => {},
    onStats?: (stats: CallStats) => void,
  ) {
    this.send = send;
    this.rtcConfig = rtcConfig;
    this.onChange = onChange;
    this.onLocal = onLocal;
    this.onRemote = onRemote;
    this.log = log;
    this.onStats = onStats;
  }

  snapshot(): CallState {
    return { ...this.state };
  }

  private publish(patch: Partial<CallState>): void {
    this.state = { ...this.state, ...patch };
    this.onChange(this.snapshot());
  }

  private async ensurePeerConnection(withVideo: boolean): Promise<RTCPeerConnection> {
    if (this.pc) return this.pc;
    if (this.pcPromise) return this.pcPromise;
    this.pcPromise = this.createPeerConnection(withVideo);
    try {
      return await this.pcPromise;
    } finally {
      this.pcPromise = null;
    }
  }

  private async createPeerConnection(withVideo: boolean): Promise<RTCPeerConnection> {
    if (!navigator.mediaDevices?.getUserMedia) {
      throw new Error('Media devices are not available in this browser.');
    }
    const iceServers = await this.rtcConfig().catch(() => [] as RTCIceServer[]);
    let stream: MediaStream;
    try {
      stream = await navigator.mediaDevices.getUserMedia({ audio: true, video: withVideo });
    } catch (error) {
      // A video call can still work as audio-only if no camera is available.
      if (!withVideo) throw error;
      stream = await navigator.mediaDevices.getUserMedia({ audio: true, video: false });
    }
    this.localStream = stream;
    this.cameraTrack = stream.getVideoTracks()[0] || null;
    this.onLocal(stream);

    const pc = new RTCPeerConnection({ iceServers });
    stream.getTracks().forEach((track) => pc.addTrack(track, stream));
    pc.onicecandidate = (event) => {
      if (!event.candidate) return;
      // Desktop's WebView2 engine reads data.candidate, so keep the same shape
      // that the desktop client itself sends.
      this.signal('ice', { candidate: event.candidate.toJSON() });
    };
    pc.ontrack = (event) => {
      const remote = event.streams[0]
        || new MediaStream(event.track ? [event.track] : []);
      this.onRemote(remote);
    };
    pc.onconnectionstatechange = () => {
      this.log('call connection: ' + pc.connectionState);
      if (pc.connectionState === 'connected') {
        this.publish({ phase: 'active', error: undefined });
        this.startStats(pc);
      }
      if (pc.connectionState === 'failed') {
        this.publish({ error: 'Connection failed.' });
        this.stopStats();
      }
    };
    this.pc = pc;
    for (const candidate of this.pendingIce) {
      try { await pc.addIceCandidate(candidate); } catch { /* stale candidate */ }
    }
    this.pendingIce = [];
    return pc;
  }

  private startStats(pc: RTCPeerConnection): void {
    if (this.statsTimer !== null || !this.onStats) return;
    void this.pollStats(pc);
    this.statsTimer = window.setInterval(() => void this.pollStats(pc), 2000);
  }

  private stopStats(): void {
    if (this.statsTimer !== null) window.clearInterval(this.statsTimer);
    this.statsTimer = null;
    this.statsHistory = [];
  }

  private async pollStats(pc: RTCPeerConnection): Promise<void> {
    if (!this.onStats || pc.connectionState !== 'connected') return;
    try {
      const report = await pc.getStats();
      let rttMs: number | undefined;
      let jitterMs: number | undefined;
      let packetsLost: number | undefined;
      let packetsReceived: number | undefined;
      report.forEach((raw) => {
        const stat = raw as unknown as Record<string, unknown>;
        const type = String(stat.type || '');
        if (type === 'candidate-pair' && (stat.selected || stat.nominated)) {
          const value = Number(stat.currentRoundTripTime ?? stat.roundTripTime);
          if (Number.isFinite(value)) rttMs = Math.round(value * 1000);
        }
        if (type === 'remote-inbound-rtp' && String(stat.kind || '') === 'audio') {
          const value = Number(stat.roundTripTime);
          if (Number.isFinite(value)) rttMs = Math.round(value * 1000);
        }
        if (type === 'inbound-rtp' && String(stat.kind || '') === 'audio') {
          const jitter = Number(stat.jitter);
          if (Number.isFinite(jitter)) jitterMs = jitter * 1000;
          const lost = Number(stat.packetsLost);
          if (Number.isFinite(lost)) packetsLost = lost;
          const received = Number(stat.packetsReceived);
          if (Number.isFinite(received)) packetsReceived = received;
        }
      });
      this.statsHistory = [...this.statsHistory, { jitter: jitterMs ?? 0, rtt: rttMs }].slice(-15);
      this.onStats({
        rttMs,
        jitterMs,
        packetsLost,
        packetsReceived,
        history: [...this.statsHistory],
      });
    } catch {
      // Stats are best-effort; a failed poll must not affect the call.
    }
  }

  private signal(kind: string, data: unknown): void {
    if (!this.state.callId) return;
    this.send({
      type: 'call.signal',
      callId: this.state.callId,
      chatId: this.state.chatId,
      kind,
      data,
    });
  }

  private async applyOffer(kind: 'offer' | 'renegotiate', data: RTCSessionDescriptionInit): Promise<void> {
    const pc = await this.ensurePeerConnection(this.state.withVideo);
    await pc.setRemoteDescription(data);
    const answer = await pc.createAnswer();
    await pc.setLocalDescription(answer);
    this.signal(kind === 'offer' ? 'answer' : 'renegotiate-answer', answer);
  }

  async startOutgoing(chatId: string, peerId: string, withVideo: boolean): Promise<void> {
    if (this.state.phase !== 'idle' && this.state.phase !== 'ended') return;
    this.clearScheduledIdle();
    if (this.state.phase === 'ended') this.cleanup();
    const callId = newCallId();
    this.acceptSent = false;
    this.pendingIce = [];
    this.pendingRemote = null;
    this.publish({
      phase: 'outgoing', callId, chatId, peerId, withVideo,
      muted: false, deafened: false, screenSharing: false, error: undefined,
    });
    // Register the call first, before any awaited media work. getUserMedia can
    // wait on the browser permission prompt; the callee must see the invite
    // immediately (desktop does the same).
    this.send({ type: 'call.invite', chatId, callId, video: withVideo });
    this.armRingTimer();
    try {
      await this.ensurePeerConnection(withVideo);
    } catch (error) {
      this.publish({ error: errorMessage(error) });
      this.end('error');
    }
  }

  async accept(): Promise<void> {
    if (!this.state.callId) return;
    if (this.state.phase !== 'incoming' && this.state.phase !== 'connecting') return;
    const callId = this.state.callId;
    const chatId = this.state.chatId;
    // Send the answer before any awaited media work: an early offer from the
    // desktop peer can otherwise flip us to "connecting" and swallow the click.
    if (!this.acceptSent) {
      this.acceptSent = true;
      this.send({ type: 'call.accept', callId, chatId });
    }
    try {
      await this.ensurePeerConnection(this.state.withVideo);
      // Desktop sends its offer as soon as the invite is routed. Keep it until
      // the user accepts instead of silently answering an incoming call.
      const pending = this.pendingRemote;
      this.pendingRemote = null;
      if (pending) await this.applyOffer(pending.kind, pending.data);
      this.publish({ phase: 'connecting', error: undefined });
    } catch (error) {
      this.publish({ error: errorMessage(error) });
      this.end('error');
    }
  }

  reject(): void {
    if (!this.state.callId) return;
    this.send({ type: 'call.reject', callId: this.state.callId, chatId: this.state.chatId });
    this.cleanup();
  }

  end(reason = 'hangup'): void {
    if (this.state.callId) {
      this.send({
        type: 'call.end',
        callId: this.state.callId,
        chatId: this.state.chatId,
        reason,
      });
    }
    this.cleanup();
  }

  toggleMute(): void {
    const muted = !this.state.muted;
    this.localStream?.getAudioTracks().forEach((track) => { track.enabled = !muted; });
    this.signal('media-state', { muted });
    this.publish({ muted });
  }

  toggleDeafen(): void {
    const deafened = !this.state.deafened;
    this.signal('media-state', { deafened });
    this.publish({ deafened });
  }

  async toggleScreenShare(options?: ScreenShareOptions): Promise<void> {
    if (this.state.screenSharing) {
      this.stopScreenShare();
      return;
    }
    if (!this.pc) return;
    if (!navigator.mediaDevices?.getDisplayMedia) {
      this.publish({ error: 'Screen sharing is not supported in this browser.' });
      return;
    }
    try {
      let constraints: DisplayMediaStreamOptions = { video: true, audio: false };
      if (options) {
        const width = options.quality === '720p' ? 1280
          : options.quality === '1080p' ? 1920
            : options.quality === '1440p' ? 2560 : 1600;
        const height = Math.round(width * 9 / 16);
        const fps = Math.max(15, Math.min(60, options.fps || 30));
        const video: MediaTrackConstraints & { cursor?: string } = {
          frameRate: { ideal: fps },
          width: { ideal: width },
          height: { ideal: height },
          cursor: options.showCursor === false ? 'never' : 'always',
        };
        constraints = {
          video,
          audio: false,
        };
      }
      const stream = await navigator.mediaDevices.getDisplayMedia(constraints);
      const track = stream.getVideoTracks()[0];
      const sender = this.pc.getSenders().find((item) => item.track?.kind === 'video');
      if (sender && track) await sender.replaceTrack(track);
      this.displayStream = stream;
      this.publish({ screenSharing: true });
      if (track) {
        track.onended = () => this.stopScreenShare();
      }
      this.signal('screen-stop', { sharing: false });
    } catch (error) {
      this.publish({ error: errorMessage(error) });
    }
  }

  private stopScreenShare(): void {
    const sender = this.pc?.getSenders().find((item) => item.track?.kind === 'video');
    if (sender && this.cameraTrack) void sender.replaceTrack(this.cameraTrack);
    this.displayStream?.getTracks().forEach((track) => track.stop());
    this.displayStream = null;
    if (this.state.screenSharing) this.signal('screen-stop', { sharing: true });
    this.publish({ screenSharing: false });
  }

  async handleEvent(event: WsEvent): Promise<void> {
    const callId = typeof event.callId === 'string' ? event.callId : '';
    const chatId = typeof event.chatId === 'string' ? event.chatId : '';
    switch (event.type) {
      case 'call.invite':
        if (this.state.phase !== 'idle' && this.state.phase !== 'ended') {
          this.send({ type: 'call.reject', callId, chatId });
          return;
        }
        this.clearScheduledIdle();
        if (this.state.phase === 'ended') this.cleanup();
        this.acceptSent = false;
        this.pendingIce = [];
        this.pendingRemote = null;
        this.publish({
          phase: 'incoming',
          callId,
          chatId,
          peerId: typeof event.fromUserId === 'string' ? event.fromUserId : undefined,
          // Desktop's engine is audio-only; the server now relays the caller's video flag.
          withVideo: event.video === true,
          error: undefined,
        });
        return;
      case 'call.accepted':
        if (callId !== this.state.callId || this.state.phase !== 'outgoing') return;
        this.disarmRingTimer();
        try {
          const pc = await this.ensurePeerConnection(this.state.withVideo);
          const offer = await pc.createOffer();
          await pc.setLocalDescription(offer);
          this.signal('offer', offer);
          this.publish({ phase: 'connecting' });
        } catch (error) {
          this.publish({ error: errorMessage(error) });
        }
        return;
      case 'call.rejected':
        if (callId && callId !== this.state.callId) return;
        this.publish({ error: 'Call declined.' });
        this.cleanup();
        return;
      case 'call.ended':
        if (callId && callId !== this.state.callId) return;
        if (event.reason === 'no-answer' && (this.state.phase === 'outgoing' || this.state.phase === 'incoming')) {
          // Сервер снял гудки по таймауту дозвона: держим оверлей с ошибкой.
          this.publish({ phase: 'ended', error: noAnswerText() });
          this.scheduleIdle();
          return;
        }
        this.cleanup();
        return;
      case 'call.peer-rejoined':
        if (callId !== this.state.callId || !this.pc) return;
        try {
          const pc = this.pc;
          const offer = await pc.createOffer({ iceRestart: true });
          await pc.setLocalDescription(offer);
          this.signal('renegotiate', offer);
        } catch (error) {
          this.log('rejoin failed: ' + errorMessage(error));
        }
        return;
      case 'call.signal': {
        if (!callId || callId !== this.state.callId) return;
        const kind = typeof event.kind === 'string' ? event.kind : '';
        if (kind === 'media-state') {
          const data = asData(event.data) as { muted?: boolean; deafened?: boolean } | null;
          this.log(`peer media muted=${data?.muted === true} deafened=${data?.deafened === true}`);
          return;
        }
        if (kind === 'screen-stop') return;
        const data = asData(event.data);
        try {
          if (kind === 'offer' || kind === 'renegotiate') {
            if (this.state.phase === 'incoming' && !this.acceptSent) {
              this.pendingRemote = { kind, data: data as RTCSessionDescriptionInit };
              return;
            }
            await this.applyOffer(kind, data as RTCSessionDescriptionInit);
            this.publish({ phase: 'connecting' });
          } else if (kind === 'answer' || kind === 'renegotiate-answer') {
            if (!this.pc) return;
            await this.pc.setRemoteDescription(data as RTCSessionDescriptionInit);
          } else if (kind === 'ice') {
            // Both clients wrap the candidate in { candidate: ... }; older
            // web clients sent the candidate object directly.
            const wrapped = data as { candidate?: RTCIceCandidateInit } | null;
            const candidate = wrapped?.candidate
              ? wrapped.candidate
              : data as RTCIceCandidateInit | null;
            if (!candidate || !(candidate as RTCIceCandidateInit).candidate) return;
            if (!this.pc) {
              this.pendingIce.push(candidate);
              return;
            }
            await this.pc.addIceCandidate(candidate);
          }
        } catch (error) {
          this.log('signal ' + kind + ' failed: ' + errorMessage(error));
        }
        return;
      }
      default:
        return;
    }
  }

  /** Гудки дольше двух минут — сбрасываем звонок с ошибкой и цитатой. */
  private armRingTimer(): void {
    this.disarmRingTimer();
    this.ringTimer = window.setTimeout(() => {
      this.ringTimer = null;
      if (this.state.phase !== 'outgoing') return;
      this.log('no answer timeout');
      // Фаза ended держит оверлей с ошибкой; в idle уходим через 8 секунд.
      this.publish({ phase: 'ended', error: noAnswerText() });
      const callId = this.state.callId;
      const chatId = this.state.chatId;
      if (callId) this.send({ type: 'call.end', callId, chatId, reason: 'no-answer' });
      this.scheduleIdle();
    }, 120_000);
  }

  private disarmRingTimer(): void {
    if (this.ringTimer !== null) {
      window.clearTimeout(this.ringTimer);
      this.ringTimer = null;
    }
  }

  private scheduleIdle(): void {
    if (this.endedTimer !== null) window.clearTimeout(this.endedTimer);
    this.endedTimer = window.setTimeout(() => {
      this.endedTimer = null;
      this.cleanup();
    }, 8_000);
  }

  private clearScheduledIdle(): void {
    if (this.endedTimer !== null) {
      window.clearTimeout(this.endedTimer);
      this.endedTimer = null;
    }
  }

  cleanup(): void {
    this.stopStats();
    this.disarmRingTimer();
    this.clearScheduledIdle();
    this.acceptSent = false;
    this.pendingIce = [];
    this.pendingRemote = null;
    this.displayStream?.getTracks().forEach((track) => track.stop());
    this.localStream?.getTracks().forEach((track) => track.stop());
    try { this.pc?.close(); } catch { /* ignore */ }
    this.pc = null;
    this.pcPromise = null;
    this.localStream = null;
    this.displayStream = null;
    this.cameraTrack = null;
    this.onLocal(null);
    this.onRemote(null);
    this.publish({
      phase: 'idle', callId: undefined, chatId: undefined, peerId: undefined,
      muted: false, deafened: false, screenSharing: false,
    });
  }
}

function errorMessage(error: unknown): string {
  return error instanceof Error ? error.message : String(error);
}

const NO_ANSWER_QUOTES = [
  '“Time and money are largely interchangeable.”\nWinston Churchill',
  '“Time is the most valuable thing a man can spend.”\nTheophrastus',
  '“Ordinary people merely think how they shall spend their time; a man of talent tries to use it.”\nArthur Schopenhauer',
  '“Nothing is a waste of time if you use the experience wisely.”\nAuguste Rodin',
  '“Patience is bitter, but its fruit is sweet.”\nJean-Jacques Rousseau',
  '“Silence is one of the great arts of conversation.”\nMarcus Tullius Cicero',
];

function noAnswerText(): string {
  const quote = NO_ANSWER_QUOTES[Math.floor(Math.random() * NO_ANSWER_QUOTES.length)];
  return `Don't waste your money, nobody is picking up.\n${quote}`;
}

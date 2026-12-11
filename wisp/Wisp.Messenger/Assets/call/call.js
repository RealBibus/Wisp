(() => {
  'use strict';

  const bridge = () => window.chrome && window.chrome.webview &&
    window.chrome.webview.hostObjects && window.chrome.webview.hostObjects.callBridge;

  function fire(name, arg) {
    // The Avalonia WebView bridge only exposes chrome.webview.postMessage
    // (same as Assets/voice/recorder.js). hostObjects.callBridge exists in the
    // legacy WPF host only; without postMessage first, every engine message
    // (offer/answer/ICE/status) was silently dropped.
    try {
      if (window.chrome && window.chrome.webview && window.chrome.webview.postMessage) {
        window.chrome.webview.postMessage(JSON.stringify({ channel: name, value: arg }));
        return;
      }
    } catch (_) {
      // Fall through to the legacy bridges below.
    }
    const b = bridge();
    if (b && typeof b[name] === 'function') {
      try {
        const result = b[name](arg);
        if (result && typeof result.catch === 'function') result.catch(() => {});
        return;
      } catch (_) {
        // Мост может быть ещё не готов во время навигации.
      }
    }
    if (typeof window.invokeCSharpAction === 'function') {
      try {
        window.invokeCSharpAction(JSON.stringify({ channel: name, value: arg }));
      } catch (_) { }
    }
  }

  let config = { iceServers: [{ urls: 'stun:stun.l.google.com:19302' }] };
  let polite = true;
  let pc = null;
  let localStream = null;
  let remoteStream = null;
  let remoteAudio = null;
  let remoteGainNode = null;
  let remoteSourceNode = null;
  let remoteVolume = 1.0;
  let makingOffer = false;
  let ignoreOffer = false;
  let isSettingRemoteAnswerPending = false;
  let offerSent = false;
  let expectingRemoteOffer = false;
  let disconnectTimer = null;
  let offerWatchdog = null;
  let pendingCandidates = [];
  let muted = false;
  let deafened = false;
  let screenStream = null;
  let screenSender = null;
  let remoteVideoTrack = null;
  let externalScreenCanvas = null;
  let externalScreenCtx = null;
  let externalScreenStream = null;
  let externalFramePending = false;
  let externalFramesDrawn = 0;
  let externalPixelProbe = 0;
  // The host cannot render WebView video, so the viewer side pulls frames out
  // of the page and the native UI draws them.
  let frameSender = null;

  function startFrameSender() {
    if (frameSender) return;
    const grab = document.createElement('canvas');
    const grabCtx = grab.getContext('2d');
    let busy = false;
    // ~60 ticks/s, but `busy` drops ticks while a toDataURL encode is still
    // running — the effective rate adapts to machine speed instead of
    // building a backlog.
    frameSender = setInterval(() => {
      if (busy || !remoteVideoTrack) return;
      const video = document.getElementById('remoteVideo');
      if (!video || !video.videoWidth) return;
      busy = true;
      try {
        const scale = Math.min(1, 1600 / video.videoWidth);
        grab.width = Math.round(video.videoWidth * scale);
        grab.height = Math.round(video.videoHeight * scale);
        grabCtx.drawImage(video, 0, 0, grab.width, grab.height);
        fire('videoFrame', grab.toDataURL('image/jpeg', 0.7));
      } catch (_) {}
      busy = false;
    }, 16);
  }

  function stopFrameSender() {
    if (frameSender) { clearInterval(frameSender); frameSender = null; }
  }

  // Speaking detection
  let audioCtx = null;
  let localAnalyser = null;
  let remoteAnalyser = null;
  let localData = null;
  let remoteData = null;
  let speakingTimer = null;
  let localSpeaking = false;
  let remoteSpeaking = false;

  let statsTimer = null;
  let lastStats = { bytesReceived: 0, timestamp: 0, packetsLost: 0, packetsReceived: 0 };
  let jitterHistory = [];
  let transportLocalCertId = null;
  let transportRemoteCertId = null;
  let lastLocalCert = null;
  let lastRemoteCert = null;
  let lastStatusText = '';

  function status(text) {
    const t = String(text);
    if (t === lastStatusText && (t === 'Connected' || t === 'Reconnecting…')) return;
    lastStatusText = t;
    fire('status', t);
  }

  function emit(kind, data) {
    fire('signal', JSON.stringify({ kind, data }));
  }

  function emitSpeaking() {
    fire('speaking', JSON.stringify({ local: !!localSpeaking, remote: !!remoteSpeaking }));
  }

  // Diagnostics channel: everything here lands in the host's call.log.
  function log(message) {
    fire('log', String(message));
  }

  function jsError(where, err) {
    const msg = err && err.message ? err.message : String(err);
    fire('log', 'JS ERROR at ' + where + ': ' + msg);
  }

  function ensureRemoteAudio() {
    if (!remoteAudio) {
      remoteAudio = new Audio();
      remoteAudio.autoplay = true;
    }
    // When remote audio is routed through WebAudio GainNode, keep element muted to avoid double playback.
    remoteAudio.muted = !!deafened || !!remoteGainNode;
    return remoteAudio;
  }

  function applyRemoteVolume() {
    const v = Math.max(0, Math.min(4, Number(remoteVolume) || 1));
    remoteVolume = v;
    if (remoteGainNode) {
      try { remoteGainNode.gain.value = deafened ? 0 : v; } catch (_) {}
    }
    if (remoteAudio) {
      remoteAudio.muted = !!deafened || !!remoteGainNode;
      if (!remoteGainNode) {
        try { remoteAudio.volume = Math.max(0, Math.min(1, deafened ? 0 : v)); } catch (_) {}
      }
    }
  }

  const audioConstraints = {
    echoCancellation: true,
    noiseSuppression: true,
    // AGC compensates a low Windows mic level (a common cause of clipped word
    // tails); Discord and Zoom keep it on by default.
    autoGainControl: true,
    channelCount: { ideal: 1 },
    sampleRate: { ideal: 48000 }
  };

  function attachSelfView() {
    const el = document.getElementById('selfVideo');
    if (!el) return;
    const hasVideo = !!localStream && localStream.getVideoTracks().length > 0;
    if (!hasVideo) {
      try { el.pause(); el.srcObject = null; } catch (_) {}
      el.style.display = 'none';
      return;
    }
    el.srcObject = localStream;
    el.style.display = 'block';
    const play = el.play();
    if (play && typeof play.catch === 'function') play.catch(() => {});
  }

  function getUserMediaWithTimeout(constraints, timeoutMs) {
    // WebView2 occasionally never resolves getUserMedia (mic held by another
    // engine/app). Without a timeout the whole call stalls at "Connecting…"
    // forever, so race it and fail fast instead.
    return new Promise((resolve, reject) => {
      let settled = false;
      const timer = setTimeout(() => {
        if (settled) return;
        settled = true;
        reject(new Error('getUserMedia timed out after ' + Math.round(timeoutMs / 1000) + 's'));
      }, timeoutMs);
      navigator.mediaDevices.getUserMedia(constraints).then(
        (stream) => {
          if (settled) { try { stream.getTracks().forEach(t => t.stop()); } catch (_) {} return; }
          settled = true;
          clearTimeout(timer);
          resolve(stream);
        },
        (err) => {
          if (settled) return;
          settled = true;
          clearTimeout(timer);
          reject(err);
        }
      );
    });
  }

  async function ensureLocalMedia() {
    if (localStream) return localStream;
    if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) {
      log('mic unavailable: getUserMedia API missing');
      return null;
    }
    try {
      localStream = await getUserMediaWithTimeout({
        audio: audioConstraints,
        video: { width: { ideal: 640 }, height: { ideal: 360 }, frameRate: { ideal: 30 } }
      }, 8000);
    } catch (videoError) {
      // A missing/denied/hung camera must not break voice calls.
      try {
        localStream = await getUserMediaWithTimeout({ audio: audioConstraints, video: false }, 8000);
      } catch (audioError) {
        // Last resort: continue without local media so the call still connects;
        // the user sees why there is no sound instead of an eternal "Connecting…".
        const reason = audioError && audioError.message ? audioError.message : String(audioError);
        log('mic unavailable: ' + reason);
        status('Mic unavailable');
        return null;
      }
    }
    attachSelfView();
    attachLocalAnalyser();
    return localStream;
  }

  function ensureAudioContext() {
    if (audioCtx) return audioCtx;
    const Ctx = window.AudioContext || window.webkitAudioContext;
    if (!Ctx) return null;
    audioCtx = new Ctx();
    return audioCtx;
  }

  function attachLocalAnalyser() {
    const ctx = ensureAudioContext();
    if (!ctx || !localStream) return;
    try {
      const source = ctx.createMediaStreamSource(localStream);
      localAnalyser = ctx.createAnalyser();
      localAnalyser.fftSize = 512;
      localAnalyser.smoothingTimeConstant = 0.4;
      source.connect(localAnalyser);
      localData = new Uint8Array(localAnalyser.frequencyBinCount);
    } catch (_) {}
  }

  function attachRemoteAnalyser(stream) {
    const ctx = ensureAudioContext();
    if (!ctx || !stream) return;
    try {
      if (remoteSourceNode) {
        try { remoteSourceNode.disconnect(); } catch (_) {}
        remoteSourceNode = null;
      }
      const source = ctx.createMediaStreamSource(stream);
      remoteSourceNode = source;

      remoteAnalyser = ctx.createAnalyser();
      remoteAnalyser.fftSize = 512;
      remoteAnalyser.smoothingTimeConstant = 0.4;
      source.connect(remoteAnalyser);
      remoteData = new Uint8Array(remoteAnalyser.frequencyBinCount);

      remoteGainNode = ctx.createGain();
      remoteGainNode.gain.value = deafened ? 0 : Math.max(0, Math.min(2, Number(remoteVolume) || 1));
      source.connect(remoteGainNode);
      remoteGainNode.connect(ctx.destination);

      if (remoteAudio) remoteAudio.muted = true;
    } catch (_) {
      remoteGainNode = null;
      remoteSourceNode = null;
      if (remoteAudio) {
        remoteAudio.muted = !!deafened;
        try { remoteAudio.volume = Math.max(0, Math.min(1, deafened ? 0 : (Number(remoteVolume) || 1))); } catch (_) {}
      }
    }
  }

  function rms(data) {
    if (!data || data.length === 0) return 0;
    let sum = 0;
    for (let i = 0; i < data.length; i++) {
      const v = (data[i] - 128) / 128;
      sum += v * v;
    }
    return Math.sqrt(sum / data.length);
  }

  function startSpeakingMonitor() {
    stopSpeakingMonitor();
    speakingTimer = setInterval(() => {
      try {
        if (audioCtx && audioCtx.state === 'suspended') {
          audioCtx.resume().catch(() => {});
        }

        let nextLocal = false;
        let nextRemote = false;

        if (localAnalyser && localData && !muted) {
          localAnalyser.getByteTimeDomainData(localData);
          nextLocal = rms(localData) > 0.035;
        }
        if (remoteAnalyser && remoteData) {
          remoteAnalyser.getByteTimeDomainData(remoteData);
          nextRemote = rms(remoteData) > 0.03;
        }

        if (nextLocal !== localSpeaking || nextRemote !== remoteSpeaking) {
          localSpeaking = nextLocal;
          remoteSpeaking = nextRemote;
          emitSpeaking();
        }
      } catch (_) {}
    }, 150);
  }

  function stopSpeakingMonitor() {
    if (speakingTimer !== null) {
      clearInterval(speakingTimer);
      speakingTimer = null;
    }
    if (localSpeaking || remoteSpeaking) {
      localSpeaking = false;
      remoteSpeaking = false;
      emitSpeaking();
    }
  }

  async function collectStats() {
    if (!pc || pc.signalingState === 'closed') return;
    try {
      const stats = await pc.getStats();
      let rttMs = null;
      let jitterMs = null;
      let packetsLost = null;
      let packetsReceived = null;
      let audioLevel = null;
      let bytesReceived = null;
      let bytesSent = null;
      let codec = null;
      let timestamp = Date.now();
      let localCert = null;
      let remoteCert = null;
      const certFps = {};

      stats.forEach(report => {
        if (report.type === 'candidate-pair' && report.state === 'succeeded' && report.nominated !== false) {
          if (typeof report.currentRoundTripTime === 'number') rttMs = report.currentRoundTripTime * 1000;
        }
        if (report.type === 'transport') {
          if (report.localCertificateId) transportLocalCertId = report.localCertificateId;
          if (report.remoteCertificateId) transportRemoteCertId = report.remoteCertificateId;
        }
        if (report.type === 'certificate' && report.fingerprint) {
          certFps[report.id] = report.fingerprint;
        }
        if (report.type === 'inbound-rtp' && report.kind === 'audio' && !report.isRemote) {
          if (typeof report.jitter === 'number') jitterMs = report.jitter * 1000;
          if (typeof report.packetsLost === 'number') packetsLost = report.packetsLost;
          if (typeof report.packetsReceived === 'number') packetsReceived = report.packetsReceived;
          if (typeof report.audioLevel === 'number') audioLevel = report.audioLevel;
          if (typeof report.bytesReceived === 'number') bytesReceived = report.bytesReceived;
        }
        if (report.type === 'outbound-rtp' && report.kind === 'audio' && !report.isRemote) {
          if (typeof report.bytesSent === 'number') bytesSent = report.bytesSent;
        }
        if (report.type === 'codec' && report.mimeType && String(report.mimeType).toLowerCase().startsWith('audio/')) {
          codec = report.mimeType;
        }
      });

      // Fallback RTT from remote-inbound-rtp
      if (rttMs === null) {
        stats.forEach(report => {
          if (report.type === 'remote-inbound-rtp' && report.kind === 'audio') {
            if (typeof report.roundTripTime === 'number') rttMs = report.roundTripTime * 1000;
          }
        });
      }

      if (jitterMs !== null) {
        jitterHistory.push({ t: timestamp, jitter: Math.round(jitterMs * 10) / 10, rtt: rttMs !== null ? Math.round(rttMs) : null });
        if (jitterHistory.length > 60) jitterHistory.shift();
      }

      // DTLS-сертификаты звонка: отпечатки обеих сторон — основа safety number.
      localCert = transportLocalCertId ? (certFps[transportLocalCertId] || null) : null;
      remoteCert = transportRemoteCertId ? (certFps[transportRemoteCertId] || null) : null;
      if (localCert) lastLocalCert = localCert;
      if (remoteCert) lastRemoteCert = remoteCert;

      if (lastStatusText === 'Reconnecting…' && pc && (pc.connectionState === 'connected' || pc.iceConnectionState === 'connected' || pc.iceConnectionState === 'completed')) {
        markConnected();
      }

      const payload = {
        rttMs: rttMs !== null ? Math.round(rttMs) : null,
        jitterMs: jitterMs !== null ? Math.round(jitterMs * 10) / 10 : null,
        packetsLost,
        packetsReceived,
        audioLevel,
        bytesReceived,
        bytesSent,
        codec,
        localCert: lastLocalCert,
        remoteCert: lastRemoteCert,
        history: jitterHistory.slice(-30)
      };
      fire('stats', JSON.stringify(payload));
    } catch (_) {}
  }

  function startStatsMonitor() {
    stopStatsMonitor();
    jitterHistory = [];
    transportLocalCertId = null;
    transportRemoteCertId = null;
    lastLocalCert = null;
    lastRemoteCert = null;
    lastStats = { bytesReceived: 0, timestamp: 0, packetsLost: 0, packetsReceived: 0 };
    statsTimer = setInterval(() => { collectStats(); }, 1000);
    collectStats();
  }

  function stopStatsMonitor() {
    if (statsTimer !== null) {
      clearInterval(statsTimer);
      statsTimer = null;
    }
    jitterHistory = [];
  }

  function markConnected() {
    clearReconnectTimer();
    status('Connected');
  }

  function createPc() {
    if (pc && pc.signalingState !== 'closed') return pc;

    pc = new RTCPeerConnection(config);

    pc.onicecandidate = (event) => {
      if (event.candidate) {
        emit('ice', { candidate: event.candidate.toJSON() });
      }
    };

    pc.ontrack = (event) => {
      const track = event.track;
      const stream = event.streams[0] || new MediaStream([track]);
      if (track.kind === 'video') {
        remoteVideoTrack = track;
        const wrap = document.getElementById('wrap');
        const video = document.getElementById('remoteVideo');
        if (video) {
          video.srcObject = stream;
          const p = video.play();
          if (p && typeof p.catch === 'function') p.catch((err) => log('remote video play failed: ' + (err && err.message ? err.message : err)));
          setTimeout(() => {
            log('remote video check: playing=' + !video.paused + ' w=' + video.videoWidth + ' readyState=' + video.readyState +
                ' track=' + track.readyState + ' selfOnly=' + document.body.classList.contains('self-only') +
                ' wrap=' + (wrap ? wrap.style.display : 'null') + ' hidden=' + document.hidden);
          }, 2000);
          startFrameSender();
        }
        if (wrap) wrap.style.display = 'flex';
        showVideoControls(true);
        fire('video', true);
        fire('status', 'Screen sharing');
        const clearRemoteVideo = () => {
          if (remoteVideoTrack !== track) return;
          remoteVideoTrack = null;
          stopFrameSender();
          if (video) { try { video.pause(); video.srcObject = null; video.load(); } catch (_) {} }
          if (wrap) { wrap.style.display = 'none'; wrap.style.outline = ''; }
          showVideoControls(false);
          fire('video', false);
          fire('status', 'Connected');
        };
        track.onended = clearRemoteVideo;
        track.onmute = () => setTimeout(clearRemoteVideo, 250);
        return;
      }
      remoteStream = stream;
      const audio = ensureRemoteAudio();
      audio.srcObject = remoteStream;
      audio.muted = !!deafened;
      const play = audio.play();
      if (play && typeof play.catch === 'function') play.catch(() => {});
      attachRemoteAnalyser(remoteStream);
      applyRemoteVolume();
    };

    pc.onnegotiationneeded = async () => {
      if (!pc || pc.signalingState === 'closed') return;
      // Принимающая сторона не должна слать первоначальный offer сама —
      // она ждёт offer от вызывающего и отвечает answer.
      if (expectingRemoteOffer && !offerSent) return;

      const kind = offerSent ? 'renegotiate' : 'offer';
      makingOffer = true;
      try {
        await pc.setLocalDescription();
        emit(kind, pc.localDescription.toJSON());
        if (kind === 'offer') {
          offerSent = true;
          clearOfferWatchdog();
        }
      } catch (err) {
        jsError('negotiationneeded', err);
        status('Signal error');
      } finally {
        makingOffer = false;
      }
    };

    pc.onconnectionstatechange = () => {
      if (!pc) return;
      const state = pc.connectionState;
      if (state === 'connected') {
        markConnected();
      } else if (state === 'disconnected') {
        clearReconnectTimer();
        disconnectTimer = setTimeout(() => {
          if (!pc) return;
          if (pc.connectionState === 'connected') { markConnected(); return; }
          status('Reconnecting…');
          restartIce();
        }, 3500);
      } else if (state === 'failed') {
        clearReconnectTimer();
        status('Reconnecting…');
        try { pc.restartIce(); } catch (_) {}
      }
    };

    pc.oniceconnectionstatechange = () => {
      if (!pc) return;
      const s = pc.iceConnectionState;
      if (s === 'connected' || s === 'completed') {
        markConnected();
      }
    };

    return pc;
  }

  function clearReconnectTimer() {
    if (disconnectTimer !== null) {
      clearTimeout(disconnectTimer);
      disconnectTimer = null;
    }
  }

  // Safety net for the eternal "Connecting…" bug: if the initial offer was
  // never produced (e.g. onnegotiationneeded lost), force one after 12s.
  function scheduleOfferWatchdog() {
    clearOfferWatchdog();
    offerWatchdog = setTimeout(() => {
      offerWatchdog = null;
      if (offerSent || !pc || pc.signalingState === 'closed') return;
      log('watchdog: no offer after 12s, forcing one');
      makingOffer = true;
      pc.setLocalDescription().then(() => {
        emit('offer', pc.localDescription.toJSON());
        offerSent = true;
      }).catch((err) => jsError('offer watchdog', err)).finally(() => { makingOffer = false; });
    }, 12000);
  }

  function clearOfferWatchdog() {
    if (offerWatchdog !== null) {
      clearTimeout(offerWatchdog);
      offerWatchdog = null;
    }
  }

  function restartIce() {
    if (!pc || pc.signalingState === 'closed') return;
    try {
      pc.restartIce();
    } catch (_) {}
  }

  async function flushCandidates() {
    if (!pc || !pc.remoteDescription) return;
    const candidates = pendingCandidates;
    pendingCandidates = [];
    for (const candidate of candidates) {
      try { await pc.addIceCandidate(candidate); } catch (_) {}
    }
  }

  async function handleSignalObject(message) {
    if (!message || !message.kind) return;

    if (message.kind === 'ice') {
      const candidate = message.data && message.data.candidate;
      if (!candidate) return;
      if (pc && pc.remoteDescription) {
        try { await pc.addIceCandidate(candidate); } catch (_) {}
      } else {
        pendingCandidates.push(candidate);
      }
      return;
    }

    if (message.kind === 'screen-stop') {
      remoteVideoTrack = null;
      const wrap = document.getElementById('wrap');
      const video = document.getElementById('remoteVideo');
      if (video) { try { video.pause(); video.srcObject = null; video.load(); } catch (_) {} }
      if (wrap) wrap.style.display = 'none';
      fire('video', false);
      fire('status', 'Connected');
      return;
    }

    const connection = createPc();
    const description = message.data;
    if (!description || !description.type) return;

    ignoreOffer = false;
    const readyForOffer = !makingOffer &&
      (connection.signalingState === 'stable' || isSettingRemoteAnswerPending);
    const offerCollision = description.type === 'offer' && !readyForOffer;

    if (!polite && offerCollision) {
      ignoreOffer = true;
      return;
    }
    if (polite && offerCollision) {
      try {
        await connection.setLocalDescription({ type: 'rollback' });
      } catch (_) {}
    }

    isSettingRemoteAnswerPending = description.type === 'answer';
    try {
      await connection.setRemoteDescription(description);
    } catch (_) {
      status('Signal error');
      return;
    } finally {
      isSettingRemoteAnswerPending = false;
    }

    if (description.type === 'offer') {
      expectingRemoteOffer = false;
      offerSent = true;
    }

    await flushCandidates();

    if (description.type === 'offer') {
      try {
        await connection.setLocalDescription();
        const answerKind = message.kind === 'renegotiate' ? 'renegotiate-answer' : 'answer';
        emit(answerKind, connection.localDescription.toJSON());
      } catch (_) {
        status('Signal error');
      }
    }
  }

  function showSharePrompt(show) {
    const el = document.getElementById('sharePrompt');
    if (el) el.style.display = show ? 'flex' : 'none';
  }

  function showVideoControls(show) {
    const el = document.getElementById('videoControls');
    if (el) el.classList.toggle('visible', !!show);
  }

  document.addEventListener('DOMContentLoaded', () => {
    const startBtn = document.getElementById('shareStartBtn');
    const cancelBtn = document.getElementById('shareCancelBtn');
    if (startBtn) startBtn.addEventListener('click', async () => {
      showSharePrompt(false);
      // WebView2 has no getDisplayMedia picker UI, so the browser-based
      // share always fails here. Route to the host's native picker
      // (monitors/windows list) which captures frames externally.
      fire('screen-request', {});
    });
    if (cancelBtn) cancelBtn.addEventListener('click', () => {
      showSharePrompt(false);
      fire('screenState', JSON.stringify({ sharing: false, error: 'Screen share canceled' }));
    });

    const playBtn = document.getElementById('videoPlayBtn');
    const muteBtn = document.getElementById('videoMuteBtn');
    const fullscreenBtn = document.getElementById('videoFullscreenBtn');
    if (playBtn) playBtn.addEventListener('click', () => {
      const video = document.getElementById('remoteVideo');
      if (!video) return;
      if (video.paused) {
        const p = video.play();
        if (p && typeof p.catch === 'function') p.catch(() => {});
        playBtn.textContent = 'Pause';
      } else {
        video.pause();
        playBtn.textContent = 'Play';
      }
    });
    if (muteBtn) muteBtn.addEventListener('click', () => {
      const video = document.getElementById('remoteVideo');
      if (!video) return;
      video.muted = !video.muted;
      muteBtn.textContent = video.muted ? 'Sound off' : 'Sound on';
    });
    if (fullscreenBtn) fullscreenBtn.addEventListener('click', () => {
      const video = document.getElementById('remoteVideo');
      if (!video) return;
      try {
        if (document.fullscreenElement) document.exitFullscreen();
        else if (video.requestFullscreen) video.requestFullscreen();
      } catch (_) {}
    });
  });

  function receiveHostMessage(data) {
    try {
      let msg = data;
      if (typeof msg === 'string') { try { msg = JSON.parse(msg); } catch (_) { return; } }
      if (!msg) return;
      if (msg.type === 'screenFrame' && msg.dataUrl && window.wispCall) {
        window.wispCall.pushScreenFrame(msg.dataUrl);
      }
    } catch (_) {}
  }

  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener('message', (ev) => receiveHostMessage(ev.data));
  }
  window.addEventListener('message', (ev) => receiveHostMessage(ev.data));

  // Full engine reset: a previous call may have left a live pc/mic track
  // (its stop() can silently fail), and addTrack on the stale pc then throws
  // "A sender already exists for the track", killing the new call forever.
  function hardReset() {
    clearOfferWatchdog();
    clearReconnectTimer();
    stopFrameSender();
    try { if (pc) pc.close(); } catch (_) {}
    pc = null;
    screenSender = null;
    if (screenStream) { try { screenStream.getTracks().forEach(t => t.stop()); } catch (_) {} }
    screenStream = null;
    if (externalScreenStream) { try { externalScreenStream.getTracks().forEach(t => t.stop()); } catch (_) {} }
    externalScreenStream = null;
    externalScreenCanvas = null;
    externalScreenCtx = null;
    externalFramePending = false;
    if (localStream) { try { localStream.getTracks().forEach(t => t.stop()); } catch (_) {} }
    localStream = null;
    attachSelfView();
    remoteVideoTrack = null;
    const wrap = document.getElementById('wrap');
    const rv = document.getElementById('remoteVideo');
    if (rv) try { rv.srcObject = null; } catch (_) {}
    if (wrap) { wrap.style.display = 'none'; wrap.style.outline = ''; }
    showVideoControls(false);
    fire('video', false);
    pendingCandidates = [];
    offerSent = false;
    expectingRemoteOffer = false;
    makingOffer = false;
    ignoreOffer = false;
    isSettingRemoteAnswerPending = false;
  }

  window.wispCall = {
    prepare(politeFlag, iceConfigJson) {
      polite = !!politeFlag;
      if (iceConfigJson) {
        try { config = JSON.parse(iceConfigJson); } catch (_) {}
      }
      ensureRemoteAudio();
    },

    async startOutgoing() {
      try {
        hardReset();
        expectingRemoteOffer = false;
        offerSent = false;
        await ensureLocalMedia();
        log('outgoing: mic ' + (localStream ? 'ok' : 'unavailable'));
        const ctx = ensureAudioContext();
        if (ctx && ctx.state === 'suspended') { try { await ctx.resume(); } catch (_) {} }
        const connection = createPc();
        if (localStream) {
          localStream.getAudioTracks().forEach(t => connection.addTrack(t, localStream));
        }
        startSpeakingMonitor();
        startStatsMonitor();
        // The drained offer may have connected this pc already (startIncoming/
        // startOutgoing finish after buffered signals are forwarded) — never
        // downgrade a live "Connected" back to "Connecting…".
        if (connection.connectionState === 'connected' || connection.iceConnectionState === 'connected' || connection.iceConnectionState === 'completed') {
          markConnected();
        } else if (expectingRemoteOffer) {
          status('Connecting…');
        } else {
          status('Calling…');
        }
        scheduleOfferWatchdog();
      } catch (err) {
        jsError('startOutgoing', err);
        status('Signal error');
      }
    },

    async startIncoming() {
      try {
        hardReset();
        expectingRemoteOffer = true;
        offerSent = false;
        await ensureLocalMedia();
        log('incoming: mic ' + (localStream ? 'ok' : 'unavailable'));
        const ctx = ensureAudioContext();
        if (ctx && ctx.state === 'suspended') { try { await ctx.resume(); } catch (_) {} }
        const connection = createPc();
        if (localStream) {
          localStream.getAudioTracks().forEach(t => connection.addTrack(t, localStream));
        }
        startSpeakingMonitor();
        startStatsMonitor();
        // See startOutgoing: buffered offer may already have connected the pc.
        if (connection.connectionState === 'connected' || connection.iceConnectionState === 'connected' || connection.iceConnectionState === 'completed') {
          markConnected();
        } else {
          status('Connecting…');
        }
      } catch (err) {
        jsError('startIncoming', err);
        status('Signal error');
      }
    },

    handleSignal(json) {
      let message = json;
      if (typeof json === 'string') {
        try { message = JSON.parse(json); } catch (_) { return; }
      }
      handleSignalObject(message).catch(() => status('Signal error'));
    },

    reconnect() {
      status('Reconnecting…');
      restartIce();
    },

    setMuted(nextMuted) {
      muted = !!nextMuted;
      if (localStream) {
        localStream.getAudioTracks().forEach(track => { track.enabled = !muted; });
      }
      if (muted && localSpeaking) {
        localSpeaking = false;
        emitSpeaking();
      }
    },

    setDeafened(nextDeafened) {
      deafened = !!nextDeafened;
      ensureRemoteAudio();
      applyRemoteVolume();
    },

    setRemoteVolume(volume) {
      remoteVolume = Math.max(0, Math.min(4, Number(volume) || 1));
      ensureRemoteAudio();
      applyRemoteVolume();
      return remoteVolume;
    },

    getRemoteVolume() {
      return Math.max(0, Math.min(4, Number(remoteVolume) || 1));
    },

    async startScreenShare() {
      try {
        if (!pc || pc.signalingState === 'closed') throw new Error('No active call');
        if (screenStream || externalScreenStream) { fire('screenState', JSON.stringify({ sharing: true })); return true; }
        if (!navigator.mediaDevices || !navigator.mediaDevices.getDisplayMedia) {
          throw new Error('Screen sharing is not supported in this WebView2 runtime');
        }
        screenStream = await navigator.mediaDevices.getDisplayMedia({ video: true, audio: false });
        const track = screenStream.getVideoTracks()[0];
        if (!track) throw new Error('No screen track');
        if (screenSender && pc.getSenders().includes(screenSender)) {
          await screenSender.replaceTrack(track);
        } else {
          screenSender = pc.addTrack(track, screenStream);
        }
        track.onended = () => { try { window.wispCall.stopScreenShare(); } catch (_) {} };
        fire('screenState', JSON.stringify({ sharing: true }));
        if (remoteVideoTrack) status('Screen sharing');
        else status('Sharing your screen');
        return true;
      } catch (e) {
        const msg = e && e.message ? e.message : String(e);
        fire('screenState', JSON.stringify({ sharing: false, error: msg }));
        status('Screen share failed: ' + msg);
        throw e;
      }
    },

    async stopScreenShare() {
      try {
        showSharePrompt(false);
        if (screenSender) {
          try { await screenSender.replaceTrack(null); } catch (_) {
            try { if (pc) pc.removeTrack(screenSender); } catch (_) {}
            screenSender = null;
          }
        }
        if (screenStream) {
          screenStream.getTracks().forEach(t => t.stop());
          screenStream = null;
        }
        if (externalScreenStream) {
          externalScreenStream.getTracks().forEach(t => t.stop());
          externalScreenStream = null;
        }
        externalScreenCanvas = null;
        externalScreenCtx = null;
        externalFramePending = false;
        emit('screen-stop', {});
        if (!remoteVideoTrack) showVideoControls(false);
        fire('screenState', JSON.stringify({ sharing: false }));
        if (!remoteVideoTrack) status('Connected');
      } catch (e) {
        fire('screenState', JSON.stringify({ sharing: false, error: e && e.message ? e.message : String(e) }));
      }
      return true;
    },

    requestScreenShare() {
      showSharePrompt(true);
      return true;
    },

    async startScreenShareExternal(width, height, fps) {
      try {
        if (!pc || pc.signalingState === 'closed') throw new Error('No active call');
        if (externalScreenStream || screenStream) { fire('screenState', JSON.stringify({ sharing: true })); return true; }
        const w = Math.max(1, width|0);
        const h = Math.max(1, height|0);
        const targetFps = Math.max(10, Math.min(60, fps|0 || 30));
        externalScreenCanvas = document.createElement('canvas');
        externalScreenCanvas.width = w;
        externalScreenCanvas.height = h;
        externalScreenCtx = externalScreenCanvas.getContext('2d');
        externalScreenStream = externalScreenCanvas.captureStream(targetFps);
        const track = externalScreenStream.getVideoTracks()[0];
        if (!track) throw new Error('No canvas track');
        if (screenSender && pc.getSenders().includes(screenSender)) {
          await screenSender.replaceTrack(track);
        } else {
          screenSender = pc.addTrack(track, externalScreenStream);
        }

        // Local preview
        const wrap = document.getElementById('wrap');
        const video = document.getElementById('remoteVideo');
        if (video) {
          video.srcObject = externalScreenStream;
          const p = video.play();
          if (p && typeof p.catch === 'function') p.catch((err) => log('local share preview play failed: ' + (err && err.message ? err.message : err)));
          setTimeout(() => {
            log('local preview check: playing=' + !video.paused + ' w=' + video.videoWidth + ' readyState=' + video.readyState +
                ' selfOnly=' + document.body.classList.contains('self-only') +
                ' wrap=' + (wrap ? wrap.style.display : 'null') + ' hidden=' + document.hidden);
          }, 2000);
        }
        if (wrap) wrap.style.display = 'flex';
        showVideoControls(true);
        fire('video', true);

        // Render probe: a red outline proves the WebView visual itself is
        // composited on screen; if it is not visible, the host render is broken.
        try { if (wrap) wrap.style.outline = '10px solid #e02020'; } catch (_) {}
        externalPixelProbe = 0;

        fire('screenState', JSON.stringify({ sharing: true }));
        externalFramesDrawn = 0;
        log('screen share engine started ' + w + 'x' + h + '@' + targetFps);
        if (remoteVideoTrack) status('Screen sharing');
        else status('Sharing your screen');
        return true;
      } catch (e) {
        const msg = e && e.message ? e.message : String(e);
        fire('screenState', JSON.stringify({ sharing: false, error: msg }));
        status('Screen share failed: ' + msg);
        throw e;
      }
    },

    pushScreenFrame(dataUrl) {
      try {
        if (!externalScreenCanvas || !externalScreenCtx || externalFramePending) return false;
        externalFramePending = true;
        const img = new Image();
        img.onload = () => {
          try {
            if (externalScreenCanvas.width !== img.width || externalScreenCanvas.height !== img.height) {
              externalScreenCanvas.width = img.width;
              externalScreenCanvas.height = img.height;
            }
            externalScreenCtx.drawImage(img, 0, 0);
          } catch (err) { jsError('pushScreenFrame draw', err); }
          externalFramePending = false;
          externalFramesDrawn++;
          if (externalFramesDrawn === 1 || externalFramesDrawn % 60 === 0) {
            // Also sample the canvas center pixel: proves whether the drawn
            // JPEGs actually carry picture data (vs a black canvas).
            let px = '';
            try {
              const probe = externalScreenCtx.getImageData(
                Math.floor(externalScreenCanvas.width / 2),
                Math.floor(externalScreenCanvas.height / 2), 1, 1).data;
              px = ' centerPx=' + probe[0] + ',' + probe[1] + ',' + probe[2];
            } catch (_) {}
            log('screen frames drawn: ' + externalFramesDrawn + ' (' + img.naturalWidth + 'x' + img.naturalHeight + ')' + px);
          }
        };
        img.onerror = () => { externalFramePending = false; log('screen frame decode failed'); };
        img.src = dataUrl;
        return true;
      } catch (_) { externalFramePending = false; return false; }
    },

    stop() {
      clearReconnectTimer();
      stopSpeakingMonitor();
      stopStatsMonitor();
      stopFrameSender();
      showSharePrompt(false);
      try { if (pc) pc.close(); } catch (_) {}
      pc = null;
      if (screenSender) { try { /* pc already closed */ } catch (_) {} }
      screenSender = null;
      if (screenStream) { screenStream.getTracks().forEach(t => t.stop()); }
      screenStream = null;
      if (externalScreenStream) { externalScreenStream.getTracks().forEach(t => t.stop()); }
      externalScreenStream = null;
      externalScreenCanvas = null;
      externalScreenCtx = null;
      externalFramePending = false;
      remoteVideoTrack = null;
      const wrap = document.getElementById('wrap');
      const rv = document.getElementById('remoteVideo');
      if (rv) try { rv.srcObject = null; } catch (_) {}
      if (wrap) wrap.style.display = 'none';
      showVideoControls(false);
      fire('video', false);
      if (localStream) {
        localStream.getTracks().forEach(track => track.stop());
      }
      localStream = null;
      attachSelfView();
      remoteStream = null;
      localAnalyser = null;
      remoteAnalyser = null;
      localData = null;
      remoteData = null;
      if (remoteSourceNode) { try { remoteSourceNode.disconnect(); } catch (_) {} }
      remoteSourceNode = null;
      if (remoteGainNode) { try { remoteGainNode.disconnect(); } catch (_) {} }
      remoteGainNode = null;
      remoteVolume = 1.0;
      if (remoteAudio) {
        try { remoteAudio.srcObject = null; remoteAudio.muted = false; } catch (_) {}
      }
      pendingCandidates = [];
      offerSent = false;
      clearOfferWatchdog();
      expectingRemoteOffer = false;
      muted = false;
      deafened = false;
      status('Ended');
    },

    hasActivePc() {
      return !!(pc && pc.signalingState !== 'closed');
    }
  };

  // Uncaught engine errors must never be silent again — they used to leave
  // both peers stuck on "Connecting…" with no trace in the logs.
  window.addEventListener('error', (ev) => {
    jsError('window', ev.error || ev.message || 'unknown error');
  });
  window.addEventListener('unhandledrejection', (ev) => {
    jsError('promise', ev.reason || 'unhandled rejection');
  });
})();

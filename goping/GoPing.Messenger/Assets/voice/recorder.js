(() => {
  'use strict';

  let mediaRecorder = null;
  let chunks = [];
  let stream = null;
  let startedAt = 0;
  let cancelled = false;
  let audioCtx = null;
  let analyser = null;
  let levelTimer = null;
  let maxTimer = null;
  const MAX_DURATION_MS = 5 * 60 * 1000; // автостоп и отправка через 5 минут
  const BAND_COUNT = 28;

  function post(type, payload) {
    const message = { type, ...(payload || {}) };
    try {
      // WebView2 on Windows passes objects directly. Avalonia's other native
      // WebViews expose invokeCSharpAction and expect a JSON string instead.
      if (window.chrome && window.chrome.webview && window.chrome.webview.postMessage) {
        window.chrome.webview.postMessage(message);
        return;
      }
    } catch (_) {}
    try {
      if (typeof window.invokeCSharpAction === 'function')
        window.invokeCSharpAction(JSON.stringify(message));
    } catch (_) {}
  }

  // Никогда не отдавать "[object Object]" в UI
  function errText(e) {
    if (e == null) return 'unknown error';
    if (typeof e === 'string') return e;
    if (e.message) return String(e.message);
    if (e.name) return String(e.name);
    try { return JSON.stringify(e); } catch (_) { return String(e); }
  }
  window.addEventListener('unhandledrejection', (ev) => {
    post('error', { error: 'async error: ' + errText(ev.reason) });
  });

  async function cleanup() {
    if (levelTimer) { clearInterval(levelTimer); levelTimer = null; }
    if (maxTimer) { clearTimeout(maxTimer); maxTimer = null; }
    try { if (mediaRecorder && mediaRecorder.state !== 'inactive') mediaRecorder.stop(); } catch (_) {}
    mediaRecorder = null;
    chunks = [];
    if (stream) {
      try { stream.getTracks().forEach(t => t.stop()); } catch (_) {}
    }
    stream = null;
    analyser = null;
    if (audioCtx) {
      try { await audioCtx.close(); } catch (_) {}
      audioCtx = null;
    }
  }

  // Живая полоска частот: analyser → 28 полос, постим в WPF каждые ~60 мс.
  function startLevels() {
    try {
      audioCtx = new (window.AudioContext || window.webkitAudioContext)();
      if (audioCtx.state === 'suspended') audioCtx.resume().catch(() => {});
      const source = audioCtx.createMediaStreamSource(stream);
      analyser = audioCtx.createAnalyser();
      analyser.fftSize = 256;
      analyser.smoothingTimeConstant = 0.7;
      source.connect(analyser); // не подключаем к destination — без эха
      const bins = new Uint8Array(analyser.frequencyBinCount);
      levelTimer = setInterval(() => {
        if (!analyser) return;
        analyser.getByteFrequencyData(bins);
        // голос сидит в нижней половине спектра — берём её и группируем в полосы
        const usable = Math.floor(bins.length * 0.6);
        const bands = [];
        for (let i = 0; i < BAND_COUNT; i++) {
          const from = Math.floor(i * usable / BAND_COUNT);
          const to = Math.max(from + 1, Math.floor((i + 1) * usable / BAND_COUNT));
          let sum = 0;
          for (let j = from; j < to; j++) sum += bins[j];
          let v = sum / (to - from) / 255;
          v = Math.min(1, Math.pow(v, 0.8) * 1.25); // подъём тихих значений
          bands.push(Math.round(v * 100) / 100);
        }
        post('level', { bands });
      }, 60);
    } catch (_) { /* без анализатора запись всё равно работает */ }
  }

  function pickMime() {
    const candidates = [
      'audio/webm;codecs=opus',
      'audio/webm',
      'audio/ogg;codecs=opus',
      'audio/mp4'
    ];
    for (const m of candidates) {
      try { if (MediaRecorder.isTypeSupported(m)) return m; } catch (_) {}
    }
    return '';
  }

  async function start() {
    cancelled = false;
    await cleanup();
    if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) {
      post('error', { error: 'Microphone recording is not supported in this WebView.' });
      return;
    }
    try {
      stream = await navigator.mediaDevices.getUserMedia({ audio: true });
    } catch (e) {
      post('error', { error: 'Microphone access denied or unavailable: ' + errText(e) });
      return;
    }

    const mime = pickMime();
    try {
      mediaRecorder = mime ? new MediaRecorder(stream, { mimeType: mime }) : new MediaRecorder(stream);
    } catch (e) {
      post('error', { error: 'Failed to start recorder: ' + errText(e) });
      await cleanup();
      return;
    }
    chunks = [];
    mediaRecorder.ondataavailable = (ev) => { if (ev.data && ev.data.size > 0) chunks.push(ev.data); };
    mediaRecorder.onerror = () => post('error', { error: 'Recording failed.' });
    mediaRecorder.onstop = async () => {
      if (cancelled) { await cleanup(); return; }
      try {
        const blob = new Blob(chunks, { type: (mediaRecorder && mediaRecorder.mimeType) || mime || 'audio/webm' });
        const durationMs = Date.now() - startedAt;
        const durationSec = Math.max(1, Math.round(durationMs / 1000));
        const buffer = await blob.arrayBuffer();
        const bytes = new Uint8Array(buffer);
        let binary = '';
        const chunkSize = 0x8000;
        for (let i = 0; i < bytes.length; i += chunkSize) {
          binary += String.fromCharCode.apply(null, bytes.subarray(i, i + chunkSize));
        }
        const base64 = btoa(binary);
        post('recorded', { base64, mime: blob.type || 'audio/webm', durationSec, durationMs });
      } catch (e) {
        post('error', { error: 'Failed to encode recording.' });
      } finally {
        await cleanup();
      }
    };

    startedAt = Date.now();
    mediaRecorder.start(250);
    startLevels();
    maxTimer = setTimeout(() => { try { stop(); } catch (_) {} }, MAX_DURATION_MS);
    post('started', {});
  }

  async function stop() {
    if (!mediaRecorder || mediaRecorder.state === 'inactive') return;
    cancelled = false;
    try { mediaRecorder.stop(); } catch (e) { post('error', { error: 'Failed to stop recording.' }); }
  }

  async function cancel() {
    cancelled = true;
    await cleanup();
    post('cancelled', {});
  }

  // ===================================================================
  // Воспроизведение голосовых. Chromium (WebView2) умеет WebM/Opus и
  // playbackRate, чего нет у WPF MediaPlayer. байты приходят из C# как
  // base64 — это обходит zone-check .NET 10 и PROBLEM с PUBLIC_BASE_URL.
  // ===================================================================
  const audio = new Audio();
  audio.preload = 'auto';
  let audioObjectUrl = null;
  // Events from a previous note can arrive after switching messages. The id
  // lets C# ignore them instead of moving the new note's progress bar.
  let playingMessageId = null;

  audio.addEventListener('loadedmetadata', () => {
    post('voice:meta', { id: playingMessageId, duration: Number.isFinite(audio.duration) ? audio.duration : 0 });
  });
  audio.addEventListener('timeupdate', () => {
    post('voice:time', {
      id: playingMessageId,
      time: audio.currentTime || 0,
      duration: Number.isFinite(audio.duration) ? audio.duration : 0
    });
  });
  audio.addEventListener('ended', () => post('voice:ended', { id: playingMessageId }));
  audio.addEventListener('error', () => post('voice:error', { id: playingMessageId, error: errText(audio.error) }));
  audio.addEventListener('play', () => post('voice:state', { id: playingMessageId, playing: true }));
  audio.addEventListener('pause', () => post('voice:state', { id: playingMessageId, playing: false }));

  function bytesFromBase64(base64) {
    const binary = atob(base64 || '');
    const bytes = new Uint8Array(binary.length);
    for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
    return bytes;
  }

  function releaseAudioUrl() {
    if (audioObjectUrl) {
      try { URL.revokeObjectURL(audioObjectUrl); } catch (_) {}
      audioObjectUrl = null;
    }
  }

  function playPromise() {
    try {
      const result = audio.play();
      if (result && typeof result.catch === 'function') {
        result.catch(e => post('voice:error', { id: playingMessageId, error: errText(e) }));
      }
    } catch (e) {
      post('voice:error', { id: playingMessageId, error: errText(e) });
    }
  }

  window.voicePlayer = {
    play(arg) {
      try {
        const options = arg || {};
        playingMessageId = options.id || null;
        audio.pause();
        releaseAudioUrl();
        const blob = new Blob(
          [bytesFromBase64(options.base64)],
          { type: options.mime || 'audio/webm' }
        );
        audioObjectUrl = URL.createObjectURL(blob);
        audio.src = audioObjectUrl;
        audio.playbackRate = Math.min(4, Math.max(0.25, Number(options.rate) || 1));
        const from = Math.max(0, Number(options.from) || 0);
        if (from > 0) {
          const restore = () => {
            audio.removeEventListener('loadedmetadata', restore);
            try { audio.currentTime = Math.min(from, audio.duration || from); } catch (_) {}
          };
          audio.addEventListener('loadedmetadata', restore);
        }
        playPromise();
      } catch (e) {
        post('voice:error', { id: playingMessageId, error: errText(e) });
      }
    },
    pause() { try { audio.pause(); } catch (_) {} },
    resume() { playPromise(); },
    stop() {
      try { audio.pause(); audio.currentTime = 0; } catch (_) {}
      releaseAudioUrl();
      try { audio.removeAttribute('src'); audio.load(); } catch (_) {}
    },
    seek(seconds) {
      try { audio.currentTime = Math.max(0, Number(seconds) || 0); } catch (_) {}
    },
    setRate(rate) {
      try { audio.playbackRate = Math.min(4, Math.max(0.25, Number(rate) || 1)); } catch (_) {}
    }
  };

  window.voiceRecorder = { start, stop, cancel };

  window.voiceTranscriber = {
    // WAV 16 кГц моно для серверного движка распознавания (Vosk).
    async renderWav(arg) {
      const options = arg || {};
      const id = options.id || null;
      try {
        const bytes = bytesFromBase64(options.base64);
        const AudioCtx = window.AudioContext || window.webkitAudioContext;
        const probe = new AudioCtx();
        try {
          const decoded = await probe.decodeAudioData(
            bytes.buffer.slice(bytes.byteOffset, bytes.byteOffset + bytes.byteLength));
          const seconds = Math.min(decoded.duration, 60);
          const offline = new OfflineAudioContext(1, Math.max(1, Math.ceil(seconds * 16000)), 16000);
          const source = offline.createBufferSource();
          source.buffer = decoded;
          source.connect(offline.destination);
          source.start(0);
          const rendered = await offline.startRendering();
          const samples = rendered.getChannelData(0);
          const pcm = new Int16Array(samples.length);
          for (let i = 0; i < samples.length; i++) {
            pcm[i] = Math.round(Math.max(-1, Math.min(1, samples[i])) * 32767);
          }
          // 44-байтный WAV-заголовок, PCM 16 бит моно.
          const header = new ArrayBuffer(44);
          const view = new DataView(header);
          const str = (offset, value) => {
            for (let i = 0; i < value.length; i++) view.setUint8(offset + i, value.charCodeAt(i));
          };
          str(0, 'RIFF');
          view.setUint32(4, 36 + pcm.byteLength, true);
          str(8, 'WAVE');
          str(12, 'fmt ');
          view.setUint32(16, 16, true);
          view.setUint16(20, 1, true);
          view.setUint16(22, 1, true);
          view.setUint32(24, 16000, true);
          view.setUint32(28, 32000, true);
          view.setUint16(32, 2, true);
          view.setUint16(34, 16, true);
          str(36, 'data');
          view.setUint32(40, pcm.byteLength, true);
          const out = new Uint8Array(44 + pcm.byteLength);
          out.set(new Uint8Array(header), 0);
          out.set(new Uint8Array(pcm.buffer), 44);
          let binary = '';
          const chunkSize = 0x8000;
          for (let i = 0; i < out.length; i += chunkSize) {
            binary += String.fromCharCode.apply(null, out.subarray(i, i + chunkSize));
          }
          post('transcript:wav', { id, wavBase64: btoa(binary) });
        } finally {
          try { await probe.close(); } catch (_) {}
        }
      } catch (e) {
        post('transcript:wav', { id, wavBase64: '', error: errText(e) });
      }
    }
  };
})();

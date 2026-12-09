import { useEffect, useRef, useState } from 'react';
import type { ApiClient } from '../api';
import type { MessageDto } from '../types';
import { parseMedia } from '../utils';
import { useCachedUrl } from '../mediaCache';
import { FileBadge } from './FileBadge';
import { Icon } from './Icon';

interface Props {
  api: ApiClient;
  message: MessageDto;
  autoDownload: boolean;
  insetTop?: boolean;
  onOpen: (url: string, fileName: string, kind: string) => void;
}

interface MediaBox {
  width: number;
  height: number;
}

const DEFAULT_MEDIA_BOX: MediaBox = { width: 392, height: 220 };

/**
 * Media cards scale with the picture/video resolution inside a fixed box,
 * exactly like the desktop client (MainViewModel.MediaCardWidth/Height):
 * max 392x300, min height 110, aspect ratio preserved.
 */
function mediaBox(naturalWidth: number, naturalHeight: number): MediaBox {
  const maxWidth = 392;
  const maxHeight = 300;
  const minHeight = 110;
  if (!(naturalWidth > 0) || !(naturalHeight > 0)) return DEFAULT_MEDIA_BOX;
  const aspect = naturalWidth / naturalHeight;
  const height = Math.min(maxHeight, Math.max(minHeight, maxWidth / aspect));
  return { width: Math.round(Math.min(maxWidth, height * aspect)), height: Math.round(height) };
}

// Same formatting as the desktop client (MainViewModel.FormatSize).
function formatSize(bytes: number): string {
  if (!(bytes > 0)) return '0 B';
  const units = ['B', 'KB', 'MB', 'GB'];
  let value = bytes;
  let index = 0;
  while (value >= 1024 && index < units.length - 1) {
    value /= 1024;
    index += 1;
  }
  return index === 0 ? `${bytes} B` : `${value.toFixed(1)} ${units[index]}`;
}

export function MediaMessage({ api, message, autoDownload, insetTop, onOpen }: Props) {
  const media = parseMedia(message);
  const [loaded, setLoaded] = useState(false);
  const [requested, setRequested] = useState(autoDownload);
  const [textPreview, setTextPreview] = useState<string | null>(null);
  const [box, setBox] = useState<MediaBox>(DEFAULT_MEDIA_BOX);
  const shouldLoad = autoDownload || requested;
  const rawMediaUrl = media?.url ? api.mediaUrl(media.url) : null;
  const cachedUrl = useCachedUrl(shouldLoad ? rawMediaUrl : null);
  const transferStart = useRef<{ progress: number; time: number } | null>(null);

  // Turning automatic downloads back on should immediately reveal media.
  useEffect(() => { if (autoDownload) setRequested(true); }, [autoDownload]);

  // Track transfer speed from progress updates to estimate the remaining time.
  if (message.pending && typeof message.progress === 'number') {
    const now = Date.now();
    const start = transferStart.current;
    if (!start) transferStart.current = { progress: message.progress, time: now };
    else if (message.progress > start.progress) transferStart.current = { progress: message.progress, time: now };
  }
  const transfer = message.pending && typeof message.progress === 'number' ? message.progress : null;
  const sizeBytes = media ? Number(media.sizeBytes || 0) : 0;
  let transferLabel = '';
  if (transfer !== null) {
    const pct = Math.round(transfer * 100);
    const sent = sizeBytes > 0 ? `${formatSize(sizeBytes * transfer)} / ${formatSize(sizeBytes)}` : `${pct}%`;
    const start = transferStart.current;
    let eta = '';
    if (start && transfer > start.progress) {
      const rate = (transfer - start.progress) / Math.max(1, Date.now() - start.time); // per ms
      const seconds = Math.max(1, Math.round(((1 - transfer) / rate) / 1000));
      eta = ` · ~${seconds} s`;
    }
    transferLabel = sizeBytes > 0 ? `${pct}% · ${sent}${eta}` : `${sent}${eta}`;
  }

  useEffect(() => {
    setLoaded(false);
    setBox(DEFAULT_MEDIA_BOX);
  }, [media?.url]);

  // Inline preview for small text files, like the desktop client.
  useEffect(() => {
    if (!media) return;
    const name = media.fileName || '';
    const size = Number(media.sizeBytes || 0);
    if (!shouldLoad || !/\.(txt|md|log|json|xml|yml|yaml|csv|ts|tsx|js|jsx|css|html|htm|py|java|cs|cpp|c|h|sh|bat|ini|cfg|toml|sql|rs|go)$/i.test(name) || size > 200 * 1024) {
      setTextPreview(null);
      return;
    }
    let cancelled = false;
    fetch(api.mediaUrl(media.url || ''))
      .then((res) => res.text())
      .then((text) => { if (!cancelled) setTextPreview(text.slice(0, 2000)); })
      .catch(() => { if (!cancelled) setTextPreview(null); });
    return () => { cancelled = true; };
  }, [api, media?.url, media?.fileName, media?.sizeBytes, shouldLoad]);

  if (!media) return <span className="plain-text">{message.text}</span>;

  const url = cachedUrl || api.mediaUrl(media.url || '');
  const kind = message.kind === 'video' || /^video\//i.test(media.mime || '')
    ? 'video'
    : message.kind === 'photo' || /^image\//i.test(media.mime || '') || /\.(jpe?g|png|gif|webp)$/i.test(media.fileName || '')
      ? 'photo'
      : 'file';
  const size = sizeBytes > 0 ? ` · ${formatSize(sizeBytes)}` : '';
  const fileName = media.fileName || 'attachment';

  if (kind === 'file') {
    return (
      <button
        className="media-card media-file"
        onClick={() => {
          if (!shouldLoad) { setRequested(true); return; }
          onOpen(url, fileName, kind);
        }}
      >
        <span className="media-file-row">
          <FileBadge fileName={fileName} />
          <span className="media-file-copy">
            <b>{fileName}</b>
            <small>{kind}{size}{!shouldLoad ? ' · tap to download' : ''}</small>
          </span>
        </span>
        {textPreview !== null && (
          <pre className="media-text-preview">{textPreview}</pre>
        )}
      </button>
    );
  }

  const boxStyle = { width: `${box.width}px`, aspectRatio: `${box.width} / ${box.height}` };
  const openMedia = () => {
    if (!shouldLoad) { setRequested(true); return; }
    onOpen(url, fileName, kind);
  };

  return (
    <div className={`media-message media-${kind}${insetTop ? ' inset-top' : ''}`}>
      <button type="button" className="media-open" onClick={openMedia} aria-label={`Open ${kind}`}>
        {kind === 'photo' ? (
          <span className="media-photo-stage" style={boxStyle}>
            {shouldLoad && (
              <img
                src={url}
                alt={fileName}
                loading={message.pending ? 'eager' : 'lazy'}
                onLoad={(event) => {
                  setLoaded(true);
                  setBox(mediaBox(event.currentTarget.naturalWidth, event.currentTarget.naturalHeight));
                }}
              />
            )}
            {(!shouldLoad || (!loaded && !transfer)) && (
              <span className="media-download-overlay">
                {shouldLoad ? (
                  <span className="media-transfer-spinner" />
                ) : (
                  <>
                    <span className="media-download-circle"><Icon name="download" size={16} /></span>
                    <span className="media-download-label">Tap to download{size}</span>
                  </>
                )}
              </span>
            )}
            {transfer !== null && (
              <span className="media-transfer-overlay">
                <span className="media-transfer-spinner" />
                <span className="media-transfer-label">{transferLabel}</span>
              </span>
            )}
          </span>
        ) : (
          <span className="media-video-stage" style={boxStyle}>
            {shouldLoad && (
              <video
                src={url}
                muted
                autoPlay
                loop
                playsInline
                preload="metadata"
                onLoadedMetadata={(event) => setBox(mediaBox(event.currentTarget.videoWidth, event.currentTarget.videoHeight))}
                onLoadedData={() => setLoaded(true)}
              />
            )}
            {(!shouldLoad || (!loaded && !transfer)) && (
              <span className="media-download-overlay">
                {shouldLoad ? (
                  <span className="media-transfer-spinner" />
                ) : (
                  <>
                    <span className="media-download-circle"><Icon name="download" size={16} /></span>
                    <span className="media-download-label">Tap to download{size}</span>
                  </>
                )}
              </span>
            )}
            {transfer !== null && (
              <span className="media-transfer-overlay">
                <span className="media-transfer-spinner" />
                <span className="media-transfer-label">{transferLabel}</span>
              </span>
            )}
          </span>
        )}
      </button>
      {kind === 'photo' && (
        <span className="media-info">
          <b>{fileName}</b>
          <small>{kind}{size}</small>
        </span>
      )}
    </div>
  );
}

import type { ApiClient } from '../api';
import type { MessageDto } from '../types';
import { parseMedia } from '../utils';
import { FileBadge } from './FileBadge';
import { Icon } from './Icon';

interface Props {
  api: ApiClient;
  message: MessageDto;
  onOpen: (url: string, fileName: string, kind: string) => void;
}

export function MediaMessage({ api, message, onOpen }: Props) {
  const media = parseMedia(message);
  if (!media) return <span className="plain-text">{message.text}</span>;

  const url = api.mediaUrl(media.url || '');
  const kind = message.kind === 'video' || /^video\//i.test(media.mime || '')
    ? 'video'
    : message.kind === 'photo' || /^image\//i.test(media.mime || '') || /\.(jpe?g|png|gif|webp)$/i.test(media.fileName || '')
      ? 'photo'
      : 'file';
  const sizeBytes = Number(media.sizeBytes || 0);
  const size = sizeBytes >= 1024 * 1024
    ? ` · ${(sizeBytes / 1024 / 1024).toFixed(1)} MB`
    : sizeBytes > 0 ? ` · ${Math.max(1, Math.round(sizeBytes / 1024))} KB` : '';
  const fileName = media.fileName || 'attachment';

  return (
    <button className={`media-card media-${kind}`} onClick={() => onOpen(url, fileName, kind)}>
      {kind === 'photo' && (
        <img src={url} alt={fileName} loading={message.pending ? 'eager' : 'lazy'} />
      )}
      {kind === 'video' && (
        <span className="media-video-stage">
          <video src={url} muted autoPlay loop playsInline preload="metadata" />
          <span className="media-play-overlay"><Icon name="play" size={18} /></span>
        </span>
      )}
      {kind === 'file' && (
        <span className="media-file-row">
          <FileBadge fileName={fileName} />
          <span className="media-file-copy">
            <b>{fileName}</b>
            <small>FILE{size}</small>
          </span>
        </span>
      )}
      {(kind === 'photo' || kind === 'video') && (
        <span className="media-info">
          <b>{fileName}</b>
          <small>{kind.toUpperCase()}{size}</small>
        </span>
      )}
    </button>
  );
}

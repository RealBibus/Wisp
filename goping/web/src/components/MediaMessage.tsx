import type { ApiClient } from '../api';
import type { MessageDto } from '../types';
import { parseMedia } from '../utils';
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

  return (
    <button className={`media-card media-${kind}`} onClick={() => onOpen(url, media.fileName || 'attachment', kind)}>
      {kind === 'photo' && <img src={url} alt={media.fileName || 'Photo'} loading="lazy" />}
      {kind === 'video' && (
        <span className="media-icon" aria-hidden="true">
          <video src={url} muted preload="metadata" />
          <b><Icon name="play" size={18} /></b>
        </span>
      )}
      {kind === 'file' && <span className="media-icon"><Icon name="file" size={30} /></span>}
      <span className="media-info">
        <b>{media.fileName || 'attachment'}</b>
        <small>{kind.toUpperCase()}{size}</small>
      </span>
    </button>
  );
}

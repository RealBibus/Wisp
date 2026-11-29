import { useEffect, useState } from 'react';
import { downloadFile } from '../utils';
import { Icon } from './Icon';

interface Props {
  url: string;
  fileName: string;
  kind: string;
  onClose: () => void;
}

export function MediaPreview({ url, fileName, kind, onClose }: Props) {
  const [error, setError] = useState('');
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => { if (event.key === 'Escape') onClose(); };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [onClose]);

  return (
    <div className="modal-backdrop preview-backdrop" onMouseDown={onClose}>
      <div className="media-preview" onMouseDown={(e) => e.stopPropagation()}>
        <header>
          <span>{fileName}</span>
          <div className="row">
            <button className="secondary" onClick={() => void downloadFile(url, fileName).catch((e) => setError(String(e)))}>
              Save as
            </button>
            <button onClick={onClose} aria-label="Close"><Icon name="close" size={17} /></button>
          </div>
        </header>
        {kind === 'video'
          ? <video src={url} controls autoPlay />
          : <img src={url} alt={fileName} />}
        {error && <div className="error-box">{error}</div>}
      </div>
    </div>
  );
}

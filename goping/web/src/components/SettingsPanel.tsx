import { useState } from 'react';
import type { ApiClient } from '../api';
import { DEFAULT_SERVER, SERVER_PRESETS } from '../api';
import type { LimitsDto } from '../types';
import { Glyph } from './Icon';

interface Props {
  api: ApiClient;
  servers: string[];
  serverInput: string;
  activeServer: string;
  limits: LimitsDto | null;
  adminSecret: string;
  onServerInput: (value: string) => void;
  onServersChange: (values: string[]) => void;
  onActivateServer: (value: string) => void;
  onLimits: (limits: LimitsDto) => void;
  onAdmin: () => void;
  onClearCache: () => void;
  chatBg: string;
  onChatBg: (value: string) => void;
  chatBgDim: number;
  onChatBgDim: (value: number) => void;
  chatBgBlur: number;
  onChatBgBlur: (value: number) => void;
  chatBgMotion: boolean;
  onChatBgMotion: (value: boolean) => void;
  onClose: () => void;
}

const BG_PRESETS = [
  { id: '', label: 'None' },
  { id: 'black', label: 'Black' },
  { id: 'black-gradient', label: 'Black gradient' },
  { id: 'white', label: 'White' },
  { id: 'white-gradient', label: 'White gradient' },
];

if (typeof Image !== 'undefined') {
  for (const p of BG_PRESETS) {
    if (p.id) { const img = new Image(); img.src = `/backgrounds/messenger-bg-${p.id}.png`; }
  }
}

export function SettingsPanel(props: Props) {
  const [name, setName] = useState('');
  const [url, setUrl] = useState('');
  const [status, setStatus] = useState('');
  const [limitFields, setLimitFields] = useState<LimitsDto>(() => props.limits || {
    maxTextLength: 4000, maxVoiceSeconds: 300, maxCallMinutes: 0, maxFileBytes: 524288000,
  });
  const [capture, setCapture] = useState('Auto (WGC, then GDI)');
  const [typing, setTyping] = useState(true);
  const [native, setNative] = useState(true);

  const allServers = Array.from(new Set([...SERVER_PRESETS, ...props.servers]));

  const addServer = () => {
    const normalized = url.trim().replace(/\/+$/, '');
    if (!normalized) return;
    const values = Array.from(new Set([...props.servers, normalized]));
    props.onServersChange(values);
    setName('');
    setUrl('');
    setStatus(`Added ${name || normalized}.`);
  };

  const removeServer = () => {
    const target = url.trim().replace(/\/+$/, '') || props.serverInput.trim().replace(/\/+$/, '');
    props.onServersChange(props.servers.filter((item) => item !== target));
    setStatus('Server removed.');
  };

  const resetServers = () => {
    props.onServersChange([DEFAULT_SERVER]);
    props.onServerInput(DEFAULT_SERVER);
    props.onActivateServer(DEFAULT_SERVER);
    setStatus('Servers reset.');
  };

  const saveLimits = async () => {
    try {
      const updated = await props.api.updateLimits(props.adminSecret, {
        maxTextLength: Number(limitFields.maxTextLength),
        maxVoiceSeconds: Number(limitFields.maxVoiceSeconds),
        maxCallMinutes: Number(limitFields.maxCallMinutes),
        maxFileBytes: Number(limitFields.maxFileBytes),
      });
      props.onLimits(updated);
      setStatus('Limits saved.');
    } catch (error) {
      setStatus(error instanceof Error ? error.message : String(error));
    }
  };

  return (
    <div className="wpf-panel settings-panel">
      <div className="settings-head">
        <div className="wpf-heading">Settings</div>
        <button className="wpf-secondary" onClick={props.onClose}>Close</button>
      </div>
      <div className="settings-scroll">
        <div className="settings-content">
          <section className="settings-card">
            <div className="settings-card-title">
              <Glyph code="\uEA8F" size={16} className="accent" />
              <b>Notifications</b>
            </div>
            <label className="wpf-check"><input type="checkbox" defaultChecked /> <span>Show message notifications</span></label>
            <label className="wpf-check"><input type="checkbox" defaultChecked /> <span>Bring window to front on incoming call</span></label>
            <p className="settings-note">Call notifications are shown inside GoPing, not as Windows system notifications.</p>
          </section>

          <section className="settings-card">
            <div className="settings-card-title">
              <Glyph code="\uE7F4" size={16} className="accent" />
              <b>Screen sharing</b>
            </div>
            <div className="settings-label">Capture mode</div>
            <select value={capture} onChange={(e) => setCapture(e.target.value)} className="wpf-select">
              <option>Auto (WGC, then GDI)</option>
              <option>WGC only</option>
              <option>GDI only</option>
            </select>
            <p className="settings-note">WGC gives better performance on supported systems. Auto falls back to GDI when WGC is unavailable.</p>
          </section>

          <section className="settings-card muted-card">
            <div className="settings-card-title">
              <Glyph code="\uE945" size={16} className="muted-glyph" />
              <b>Experimental features</b>
            </div>
            <p className="settings-note">Nothing here yet. New experimental options will appear in this section.</p>
          </section>

          <section className="settings-card">
            <div className="settings-card-title"><b>Servers</b></div>
            <div className="settings-server-list">
              {allServers.map((server) => (
                <button
                  key={server}
                  className={server === props.activeServer ? 'selected' : ''}
                  onClick={() => props.onActivateServer(server)}
                >
                  {server}
                </button>
              ))}
            </div>
            <p className="settings-muted">Active server: {props.activeServer}</p>
            <div className="settings-label">Server name</div>
            <input className="wpf-field" value={name} onChange={(e) => setName(e.target.value)} />
            <div className="settings-label">Server URL</div>
            <input className="wpf-field" value={url} onChange={(e) => setUrl(e.target.value)} />
            <div className="settings-button-row">
              <button className="wpf-primary" onClick={addServer}>Add server</button>
              <button className="wpf-secondary" onClick={removeServer}>Remove</button>
              <button className="wpf-ghost" onClick={resetServers}>Reset all</button>
            </div>
          </section>

          <section className="settings-card">
            <div className="settings-card-title"><b>Limits</b></div>
            <div className="settings-label">Max text length</div>
            <input className="wpf-field" value={limitFields.maxTextLength} onChange={(e) => setLimitFields({ ...limitFields, maxTextLength: Number(e.target.value) })} />
            <div className="settings-label">Max voice seconds</div>
            <input className="wpf-field" value={limitFields.maxVoiceSeconds} onChange={(e) => setLimitFields({ ...limitFields, maxVoiceSeconds: Number(e.target.value) })} />
            <div className="settings-label">Max call minutes (0 means unlimited)</div>
            <input className="wpf-field" value={limitFields.maxCallMinutes} onChange={(e) => setLimitFields({ ...limitFields, maxCallMinutes: Number(e.target.value) })} />
            <div className="settings-label">Max file bytes</div>
            <input className="wpf-field" value={limitFields.maxFileBytes} onChange={(e) => setLimitFields({ ...limitFields, maxFileBytes: Number(e.target.value) })} />
            <button className="wpf-primary settings-save-limits" onClick={() => void saveLimits()}>Save limits</button>
            <p className="settings-note">{status}</p>
          </section>

          <section className="settings-card">
            <div className="settings-card-title"><b>Chat background</b></div>
            <div className="bg-grid">
              {BG_PRESETS.map((p) => (
                <button key={p.id || 'none'} type="button" className={'bg-tile' + (props.chatBg === p.id ? ' active' : '')} onClick={() => { if (props.chatBg !== p.id) props.onChatBg(p.id); }}>
                  <span className="bg-thumb" style={p.id ? { backgroundImage: `url(/backgrounds/messenger-bg-${p.id}.png)` } : undefined} />
                  <span className="bg-label">{p.label}</span>
                </button>
              ))}
            </div>
            {props.chatBg && (
              <div className="bg-controls">
                <div className="settings-label">Dim</div>
                <input
                  type="range"
                  className="settings-range"
                  min={0}
                  max={0.8}
                  step={0.05}
                  value={props.chatBgDim}
                  onChange={(e) => props.onChatBgDim(Number(e.target.value))}
                />
                <div className="settings-label">Blur</div>
                <input
                  type="range"
                  className="settings-range"
                  min={0}
                  max={40}
                  step={1}
                  value={props.chatBgBlur}
                  onChange={(e) => props.onChatBgBlur(Number(e.target.value))}
                />
                <label className="wpf-check">
                  <input type="checkbox" checked={props.chatBgMotion} onChange={(e) => props.onChatBgMotion(e.target.checked)} />
                  <span>Follow the cursor</span>
                </label>
              </div>
            )}
          </section>

          <section className="settings-card">
            <div className="settings-card-title"><b>Experimental</b></div>
            <label className="wpf-check"><input type="checkbox" checked={typing} onChange={(e) => setTyping(e.target.checked)} /> <span>Show typing status</span></label>
            <label className="wpf-check"><input type="checkbox" checked={native} onChange={(e) => setNative(e.target.checked)} /> <span>Native notifications</span></label>
            <button className="wpf-secondary" onClick={props.onClearCache}>Clear cache</button>
            <p className="settings-muted settings-cache-size" />
          </section>

          <section className="settings-card">
            <div className="settings-card-title"><b>Admin</b></div>
            <button className="wpf-primary" onClick={props.onAdmin}>Open admin panel</button>
            <p className="settings-note">Requires the server admin secret.</p>
          </section>
        </div>
      </div>
    </div>
  );
}

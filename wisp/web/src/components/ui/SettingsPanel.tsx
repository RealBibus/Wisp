import { useState } from 'react';
import type { ApiClient } from '../../api/api';
import type { LimitsDto } from '../../types';
import { Glyph } from './Icon';

interface Props {
  api: ApiClient;
  limits: LimitsDto | null;
  adminSecret: string;
  onLimits: (limits: LimitsDto) => void;
  onOpenAdmin: () => void;
  autoDownload: boolean;
  onAutoDownload: (value: boolean) => void;
  chatBg: string;
  onChatBg: (value: string) => void;
  chatBgDim: number;
  onChatBgDim: (value: number) => void;
  chatBgBlur: number;
  onChatBgBlur: (value: number) => void;
  chatBgMotion: boolean;
  onChatBgMotion: (value: boolean) => void;
  theme: 'dark' | 'light';
  onToggleTheme: () => void;
  onClose: () => void;
}

const BG_PRESETS = [
  { id: '', label: 'None' },
  { id: 'black', label: 'Black' },
  { id: 'black-gradient', label: 'Black gradient' },
  { id: 'white', label: 'White' },
  { id: 'white-gradient', label: 'White gradient' },
  { id: 'aurora', label: 'Aurora' },
  { id: 'bokeh', label: 'Bokeh' },
  { id: 'dots', label: 'Dots' },
  { id: 'grainy', label: 'Grainy' },
  { id: 'hex', label: 'Hex' },
  { id: 'lowpoly', label: 'Low poly' },
  { id: 'mesh', label: 'Mesh' },
  { id: 'nebula', label: 'Nebula' },
  { id: 'rings', label: 'Rings' },
  { id: 'topo', label: 'Topo' },
  { id: 'particles-video', label: 'Particles' },
  { id: 'aurora-video', label: 'Aurora' },
  { id: 'orbits-video', label: 'Orbits' },
];

export function SettingsPanel(props: Props) {
  const [status, setStatus] = useState('');
  const [limitFields, setLimitFields] = useState<LimitsDto>(() => props.limits || {
    maxTextLength: 4000, maxVoiceSeconds: 300, maxCallMinutes: 0, maxFileBytes: 524288000,
  });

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
              <Glyph code={"\uE706"} size={16} className="accent" />
              <b>Appearance and screen sharing</b>
            </div>
            <label className="wpf-check"><input type="checkbox" checked={props.theme === 'dark'} onChange={(e) => { if (e.target.checked !== (props.theme === 'dark')) props.onToggleTheme(); }} /> <span>Dark theme</span></label>
            <div className="settings-label">Chat background</div>
            <div className="bg-grid">
              {BG_PRESETS.map((p) => (
                <button key={p.id || 'none'} type="button" className={'bg-tile' + (props.chatBg === p.id ? ' active' : '')} onClick={() => { if (props.chatBg !== p.id) props.onChatBg(p.id); }}>
                  <span className="bg-thumb" style={p.id ? { backgroundImage: `url(/backgrounds/${p.id.endsWith('-video') ? `messenger-bg-${p.id.replace(/-video$/, '')}-poster` : `messenger-bg-${p.id}`}.png)` } : undefined}>
                    {p.id.endsWith('-video') && (
                      <span className="bg-animated-badge"><Glyph code={'\u25B6'} size={8} /></span>
                    )}
                  </span>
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
            <div className="settings-card-title">
              <Glyph code={"\uE8A5"} size={16} className="accent" />
              <b>Media</b>
            </div>
            <label className="wpf-check"><input type="checkbox" checked={props.autoDownload} onChange={(e) => props.onAutoDownload(e.target.checked)} /> <span>Automatically download media</span></label>
            <p className="settings-note">When off, photos and videos show a download button in the chat and are fetched only when you tap them.</p>
          </section>

          <section className="settings-card">
            <div className="settings-card-title"><b>Administration</b></div>
            <p className="settings-note">Manage service toggles, admin tokens, logs, and user roles. The server admin secret is required.</p>
            <button className="wpf-secondary" onClick={props.onOpenAdmin}>Open admin panel</button>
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

        </div>
      </div>
    </div>
  );
}

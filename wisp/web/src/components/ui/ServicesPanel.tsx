import { useEffect, useState } from 'react';
import type { ApiClient } from '../../api/api';
import type { BotDto, WallpaperDto } from '../../types';
import { Glyph } from './Icon';

interface Props {
  api: ApiClient;
  onClose: () => void;
}

function formatDate(iso?: string): string {
  if (!iso) return '';
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) return '';
  return date.toLocaleString(undefined, {
    day: 'numeric', month: 'short', year: 'numeric',
    hour: '2-digit', minute: '2-digit',
  });
}

export function ServicesPanel({ api, onClose }: Props) {
  const [service, setService] = useState<'bot' | 'wallgen'>('bot');
  const [bots, setBots] = useState<BotDto[]>([]);
  const [wallpapers, setWallpapers] = useState<WallpaperDto[]>([]);
  const [wallpaperTitle, setWallpaperTitle] = useState('');
  const [wallpaperFile, setWallpaperFile] = useState<File | null>(null);
  const [wallpaperStatus, setWallpaperStatus] = useState('');
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState('');
  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [creating, setCreating] = useState(false);
  const [createdKey, setCreatedKey] = useState<{ botName: string; apiKey: string } | null>(null);
  const [confirmDeleteId, setConfirmDeleteId] = useState<string | null>(null);
  const [editingId, setEditingId] = useState<string | null>(null);
  const [editName, setEditName] = useState('');
  const [editDescription, setEditDescription] = useState('');
  const [editGreeting, setEditGreeting] = useState('');
  const [editCapabilities, setEditCapabilities] = useState('');
  const [saving, setSaving] = useState(false);
  const [status, setStatus] = useState('');

  const loadBots = async () => {
    setLoading(true);
    setError('');
    try {
      const response = await api.bots();
      setBots(response.items || []);
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setLoading(false);
    }
  };

  const loadWallpapers = async () => {
    try {
      const response = await api.wallpapers();
      setWallpapers(response.items || []);
    } catch (e) {
      setWallpaperStatus(e instanceof Error ? e.message : String(e));
    }
  };

  useEffect(() => {
    void loadBots();
    void loadWallpapers();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [api]);

  const publishWallpaper = async () => {
    if (!wallpaperFile || !wallpaperTitle.trim()) {
      setWallpaperStatus('Enter a title and choose a PNG or JPEG image.');
      return;
    }
    setWallpaperStatus('Publishing…');
    try {
      const thumbnailData = await new Promise<string>((resolve, reject) => {
        const reader = new FileReader();
        reader.onload = () => resolve(String(reader.result));
        reader.onerror = () => reject(reader.error);
        reader.readAsDataURL(wallpaperFile);
      });
      await api.publishWallpaper({
        title: wallpaperTitle.trim(),
        settingsJson: JSON.stringify({ style: 'mesh', color: '#8b5cf6', icon: 'none', density: 30, speed: 1 }),
        thumbnailData,
      });
      setWallpaperTitle('');
      setWallpaperFile(null);
      setWallpaperStatus('Wallpaper published to the shared feed.');
      await loadWallpapers();
    } catch (e) {
      setWallpaperStatus(e instanceof Error ? e.message : String(e));
    }
  };

  const downloadWallpaper = async (item: WallpaperDto) => {
    try {
      const result = await api.downloadWallpaper(item.id);
      const link = document.createElement('a');
      link.href = result.thumbnailData;
      link.download = result.fileName;
      link.click();
    } catch (e) {
      setWallpaperStatus(e instanceof Error ? e.message : String(e));
    }
  };

  const createBot = async () => {
    const trimmedName = name.trim();
    if (!trimmedName) {
      setError('Enter a bot name.');
      return;
    }
    setCreating(true);
    setError('');
    setStatus('');
    try {
      const response = await api.createBot(trimmedName, description.trim() || undefined);
      setCreatedKey({ botName: response.bot.name, apiKey: response.apiKey });
      setName('');
      setDescription('');
      await loadBots();
      setStatus('Bot created. Copy the API key now.');
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setCreating(false);
    }
  };

  const deleteBot = async (id: string) => {
    setStatus('');
    try {
      await api.deleteBot(id);
      setBots((items) => items.filter((bot) => bot.id !== id));
      setConfirmDeleteId(null);
      setStatus('Bot removed.');
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    }
  };

  const copyKey = async () => {
    if (!createdKey) return;
    try {
      await navigator.clipboard.writeText(createdKey.apiKey);
      setStatus('API key copied.');
    } catch {
      setStatus('Could not copy the API key.');
    }
  };

  const startEdit = (bot: BotDto) => {
    setEditingId(bot.id);
    setEditName(bot.name);
    setEditDescription(bot.description || '');
    setEditGreeting(bot.greeting || '');
    setEditCapabilities(bot.capabilities || '');
    setConfirmDeleteId(null);
    setError('');
    setStatus('');
  };

  const saveEdit = async () => {
    if (!editingId) return;
    if (!editName.trim()) {
      setError('Enter a bot name.');
      return;
    }
    setSaving(true);
    setError('');
    setStatus('');
    try {
      const updated = await api.updateBot(editingId, {
        name: editName.trim(),
        description: editDescription.trim(),
        greeting: editGreeting.trim(),
        capabilities: editCapabilities.trim(),
      });
      setBots((items) => items.map((bot) => (bot.id === updated.id ? updated : bot)));
      setEditingId(null);
      setStatus('Bot updated.');
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setSaving(false);
    }
  };

  return (
    <div className="wpf-panel services-panel">
      <div className="services-head">
        <div>
          <div className="wpf-heading">Services</div>
          <p>Small tools built into Wisp</p>
        </div>
        <button className="wpf-secondary" onClick={onClose}>Close</button>
      </div>

      <div className="services-tabs" role="tablist" aria-label="Services">
        <button
          role="tab"
          aria-selected={service === 'bot'}
          className={`services-tab${service === 'bot' ? ' active' : ''}`}
          onClick={() => setService('bot')}
        >
          <Glyph code={'\uE7C1'} size={15} /> Bot Creator
        </button>
        <button
          role="tab"
          aria-selected={service === 'wallgen'}
          className={`services-tab${service === 'wallgen' ? ' active' : ''}`}
          onClick={() => setService('wallgen')}
        >
          <Glyph code={'\uE8F1'} size={15} /> Wallgen
        </button>
      </div>

      <div className="services-scroll">
        {service === 'bot' ? (
          <div className="services-content">
            <section className="service-hero">
              <div className="service-hero-icon"><Glyph code={'\uE7C1'} size={24} /></div>
              <div>
                <h2>Wisp Bot Creator</h2>
                <p>Create your own in-app Wisp bot, get an API key and connect it to your messages. No Telegram bot required.</p>
                <div className="service-badges">
                  <span>In-app bots</span>
                  <span>API key access</span>
                  <span>Desktop + web</span>
                </div>
              </div>
            </section>

            <section className="service-card">
              <div className="service-card-title">
                <Glyph code={'\uE710'} size={16} className="accent" />
                <b>Create a bot</b>
              </div>
              <label className="wpf-field-label" htmlFor="service-bot-name">Bot name</label>
              <input
                id="service-bot-name"
                className="wpf-field"
                value={name}
                maxLength={50}
                placeholder="For example: Order notifications"
                onChange={(e) => setName(e.target.value)}
              />
              <label className="wpf-field-label" htmlFor="service-bot-description">Description (optional)</label>
              <textarea
                id="service-bot-description"
                className="wpf-field service-textarea"
                value={description}
                maxLength={300}
                placeholder="What does your bot help with?"
                onChange={(e) => setDescription(e.target.value)}
              />
              <button
                className="wpf-primary service-create"
                disabled={creating || !name.trim()}
                onClick={() => void createBot()}
              >
                {creating ? 'Creating…' : 'Create bot'}
              </button>
              {error && <div className="service-error">{error}</div>}
              {status && <div className="service-status">{status}</div>}
            </section>

            {createdKey && (
              <section className="service-api-key">
                <div className="service-api-key-head">
                  <b>Bot «{createdKey.botName}» created!</b>
                  <button className="wpf-ghost small" onClick={() => setCreatedKey(null)}>Dismiss</button>
                </div>
                <div className="service-api-key-value">
                  <code>{createdKey.apiKey}</code>
                  <button className="wpf-secondary small" onClick={() => void copyKey()}>Copy</button>
                </div>
                <p>Save this API key — it won't be shown again.</p>
                <ul>
                  <li>Base URL: <code>{api.server}/api/v1</code></li>
                  <li>Header: <code>X-Bot-Api-Key: {createdKey.apiKey}</code></li>
                  <li>Send a message: <code>{'POST /api/v1/bot-api/{botId}/send'}</code></li>
                  <li>Body: <code>{'{"userId":"...","text":"..."}'}</code></li>
                </ul>
              </section>
            )}

            <section className="service-card service-how">
              <div className="service-card-title"><b>How it works</b></div>
              <ol>
                <li>Create a bot and copy its API key.</li>
                <li>Call the bot API with the <code>X-Bot-Api-Key</code> header.</li>
                <li>Send a message to a Wisp chat using the bot user ID and text.</li>
              </ol>
            </section>

            <section className="service-card">
              <div className="service-card-title service-list-title">
                <b>Your bots</b>
                <button className="wpf-ghost small" disabled={loading} onClick={() => void loadBots()}>
                  {loading ? 'Loading…' : 'Refresh'}
                </button>
              </div>
              {loading && bots.length === 0 ? (
                <div className="service-empty">Loading bots…</div>
              ) : bots.length === 0 ? (
                <div className="service-empty">No bots yet. Create your first Wisp bot above.</div>
              ) : (
                <div className="service-bot-list">
                  {bots.map((bot) => (
                    <div key={bot.id} className={`service-bot-item${editingId === bot.id ? ' editing' : ''}`}>
                      {editingId === bot.id ? (
                        <div className="service-bot-edit">
                          <b>Edit bot</b>
                          <label className="wpf-field-label" htmlFor={`edit-bot-name-${bot.id}`}>Bot name</label>
                          <input
                            id={`edit-bot-name-${bot.id}`}
                            className="wpf-field"
                            value={editName}
                            maxLength={100}
                            onChange={(e) => setEditName(e.target.value)}
                          />
                          <label className="wpf-field-label" htmlFor={`edit-bot-desc-${bot.id}`}>Description</label>
                          <textarea
                            id={`edit-bot-desc-${bot.id}`}
                            className="wpf-field service-textarea"
                            value={editDescription}
                            maxLength={1000}
                            onChange={(e) => setEditDescription(e.target.value)}
                          />
                          <label className="wpf-field-label" htmlFor={`edit-bot-greeting-${bot.id}`}>Greeting</label>
                          <textarea
                            id={`edit-bot-greeting-${bot.id}`}
                            className="wpf-field service-textarea"
                            value={editGreeting}
                            maxLength={1000}
                            placeholder="Message sent when the user writes /start"
                            onChange={(e) => setEditGreeting(e.target.value)}
                          />
                          <label className="wpf-field-label" htmlFor={`edit-bot-caps-${bot.id}`}>Capabilities</label>
                          <input
                            id={`edit-bot-caps-${bot.id}`}
                            className="wpf-field"
                            value={editCapabilities}
                            placeholder="time, weather, echo"
                            onChange={(e) => setEditCapabilities(e.target.value)}
                          />
                          <small className="service-bot-meta">Allowed: time, weather, echo (comma separated)</small>
                          <div className="service-bot-edit-actions">
                            <button className="wpf-primary small" disabled={saving} onClick={() => void saveEdit()}>
                              {saving ? 'Saving…' : 'Save'}
                            </button>
                            <button className="wpf-secondary small" disabled={saving} onClick={() => setEditingId(null)}>
                              Cancel
                            </button>
                          </div>
                        </div>
                      ) : (
                        <>
                          <div className="service-bot-info">
                            <b>{bot.name}</b>
                            {bot.description && <p>{bot.description}</p>}
                            {bot.greeting && <small className="service-bot-meta">Greeting: {bot.greeting}</small>}
                            {bot.capabilities && <small className="service-bot-meta">Capabilities: {bot.capabilities}</small>}
                            {bot.createdAt && <small>Created: {formatDate(bot.createdAt)}</small>}
                          </div>
                          {confirmDeleteId === bot.id ? (
                            <div className="service-bot-confirm">
                              <span>Remove?</span>
                              <button className="wpf-danger-ghost small" onClick={() => void deleteBot(bot.id)}>Yes</button>
                              <button className="wpf-ghost small" onClick={() => setConfirmDeleteId(null)}>No</button>
                            </div>
                          ) : (
                            <div className="service-bot-actions">
                              <button
                                className="wpf-secondary small"
                                onClick={() => startEdit(bot)}
                              >
                                Edit
                              </button>
                              <button
                                className="wpf-danger-ghost small"
                                onClick={() => setConfirmDeleteId(bot.id)}
                              >
                                Remove
                              </button>
                            </div>
                          )}
                        </>
                      )}
                    </div>
                  ))}
                </div>
              )}
            </section>
          </div>
        ) : (
          <section className="service-card wallgen-card">
            <div className="wallgen-icon"><Glyph code={'\uE8F1'} size={28} /></div>
            <h2>Wallgen community feed</h2>
            <p>Publish wallpaper images to your Wisp account. Other users can see and download them.</p>
            <label className="wpf-field-label" htmlFor="wallpaper-title">Title</label>
            <input id="wallpaper-title" className="wpf-field" value={wallpaperTitle}
              onChange={(e) => setWallpaperTitle(e.target.value)} placeholder="My wallpaper" />
            <label className="wpf-field-label" htmlFor="wallpaper-file">PNG or JPEG</label>
            <input id="wallpaper-file" type="file" accept="image/png,image/jpeg"
              onChange={(e) => setWallpaperFile(e.target.files?.[0] || null)} />
            <button className="wpf-primary service-create" onClick={() => void publishWallpaper()}>
              Publish to feed
            </button>
            {wallpaperStatus && <div className="service-status">{wallpaperStatus}</div>}
            <div className="service-bot-list">
              {wallpapers.map((item) => (
                <div key={item.id} className="service-bot-item">
                  <img src={item.thumbnailData} alt={item.title} style={{ width: 90, height: 120, objectFit: 'cover', borderRadius: 8 }} />
                  <div className="service-bot-info">
                    <b>{item.title}</b>
                    <p>@{item.authorUsername} · {item.downloads} downloads</p>
                  </div>
                  <button className="wpf-secondary small" onClick={() => void downloadWallpaper(item)}>
                    Download
                  </button>
                </div>
              ))}
              {wallpapers.length === 0 && <div className="service-empty">No wallpapers yet. Publish the first one.</div>}
            </div>
          </section>
        )}
      </div>
    </div>
  );
}

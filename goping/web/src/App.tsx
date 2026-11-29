import { useEffect, useRef, useState } from 'react';
import {
  ApiClient, ApiError, DEFAULT_SERVER, loadServers, loadSession, saveServers,
} from './api';
import { CallManager, type CallState } from './calls';
import type {
  ChatDto, ClientConfigDto, LimitsDto, MessageDto, PollDto, Session, UserDto, WsEvent,
} from './types';
import {
  formatDay, isImageFile, isVideoFile, prepareUpload,
} from './utils';
import { AdminPanel } from './components/AdminPanel';
import { CallOverlay } from './components/CallOverlay';
import { EmojiPicker } from './components/EmojiPicker';
import { Icon } from './components/Icon';
import { PollComposer } from './components/PollComposer';
import { LoginScreen } from './components/LoginScreen';
import { MediaPreview } from './components/MediaPreview';
import { MessageView } from './components/MessageView';
import { ProfilePanel } from './components/ProfilePanel';
import { VoiceRecorder } from './components/VoiceRecorder';

export default function App() {
  const [api] = useState(() => {
    const fromQuery = new URLSearchParams(window.location.search).get('server');
    const session = loadSession();
    return new ApiClient(fromQuery || session?.server || DEFAULT_SERVER, session);
  });
  const [session, setSession] = useState<Session | null>(() => loadSession());
  const [theme, setTheme] = useState<'light' | 'dark'>(() => {
    try { return localStorage.getItem('goping.theme') === 'dark' ? 'dark' : 'light'; }
    catch { return 'light'; }
  });
  const [servers, setServers] = useState<string[]>(() => loadServers());
  const [serverInput, setServerInput] = useState(() => api.server);
  const [chats, setChats] = useState<ChatDto[]>([]);
  const [activeChatId, setActiveChatId] = useState<string | null>(null);
  const [messages, setMessages] = useState<MessageDto[]>([]);
  const [pins, setPins] = useState<MessageDto[]>([]);
  const [polls, setPolls] = useState<Record<string, PollDto>>({});
  const [draft, setDraft] = useState('');
  const [replyTo, setReplyTo] = useState<MessageDto | null>(null);
  const [editing, setEditing] = useState<MessageDto | null>(null);
  const [config, setConfig] = useState<ClientConfigDto | null>(null);
  const [limits, setLimits] = useState<LimitsDto | null>(null);
  const [status, setStatus] = useState('');
  const [userQuery, setUserQuery] = useState('');
  const [chatFilter, setChatFilter] = useState('');
  const [showScroll, setShowScroll] = useState(false);
  const [uploading, setUploading] = useState(false);
  const [searchResults, setSearchResults] = useState<UserDto[]>([]);
  const [presence, setPresence] = useState<Record<string, boolean>>({});
  const [typing, setTyping] = useState<Record<string, boolean>>({});
  const [socketState, setSocketState] = useState<'offline' | 'connecting' | 'online'>('offline');
  const [preview, setPreview] = useState<{ url: string; fileName: string; kind: string } | null>(null);
  const [forwarding, setForwarding] = useState<MessageDto | null>(null);
  const [showAdmin, setShowAdmin] = useState(false);
  const [showProfile, setShowProfile] = useState(false);
  const [adminSecret, setAdminSecret] = useState('');
  const [callState, setCallState] = useState<CallState>({
    phase: 'idle', withVideo: false, muted: false, deafened: false, screenSharing: false,
  });
  const [localStream, setLocalStream] = useState<MediaStream | null>(null);
  const [remoteStream, setRemoteStream] = useState<MediaStream | null>(null);

  const apiRef = useRef(api);
  apiRef.current = api;
  const sessionRef = useRef(session);
  sessionRef.current = session;
  const activeChatRef = useRef(activeChatId);
  activeChatRef.current = activeChatId;
  const wsRef = useRef<WebSocket | null>(null);
  const reconnectRef = useRef<number | null>(null);
  const callManager = useRef<CallManager | null>(null);
  const typingTimers = useRef<Record<string, number>>({});
  const scrollRef = useRef<HTMLDivElement>(null);
  const handlers = useRef<any>(null);

  const meId = session?.user.id || '';
  const activeChat = chats.find((chat) => chat.id === activeChatId) || null;
  const peerName = activeChat?.title || activeChat?.username || 'Chat';
  const callChat = chats.find((chat) => chat.id === callState.chatId) || null;
  const callPeerName = callChat?.title || callChat?.username || (callState.peerId ? 'GoPing call' : peerName);

  useEffect(() => {
    api.onSessionChange = (next) => setSession(next);
    if (typeof Notification !== 'undefined' && Notification.permission === 'default') {
      void Notification.requestPermission().catch(() => {});
    }
    return () => { api.onSessionChange = undefined; };
  }, [api]);

  useEffect(() => {
    document.documentElement.dataset.theme = theme;
    try { localStorage.setItem('goping.theme', theme); } catch { /* private mode */ }
  }, [theme]);

  const upsertMessage = (message: MessageDto) => {
    setMessages((previous) => {
      const exists = previous.some((item) => item.id === message.id);
      const next = exists
        ? previous.map((item) => (item.id === message.id ? message : item))
        : [...previous, message];
      return next.sort((a, b) => Date.parse(a.createdAt) - Date.parse(b.createdAt));
    });
  };

  const selectChat = async (chatId: string) => {
    activeChatRef.current = chatId;
    setActiveChatId(chatId);
    setMessages([]);
    setPins([]);
    setReplyTo(null);
    setEditing(null);
    try {
      const [history, pinned] = await Promise.all([
        apiRef.current.messages(chatId, 100),
        apiRef.current.pins(chatId),
      ]);
      if (activeChatRef.current !== chatId) return;
      setMessages(history.items || []);
      setPins(pinned.items || []);
      await apiRef.current.markRead(chatId);
      setChats((items) => items.map((item) => item.id === chatId ? { ...item, unreadCount: 0 } : item));
    } catch (error) {
      setStatus(errorText(error));
    }
  };

  const loadChats = async () => {
    try {
      const response = await apiRef.current.chats(100);
      const items = response.items || [];
      setChats(items);
      if (!activeChatRef.current && items.length > 0) await selectChat(items[0].id);
    } catch (error) {
      setStatus(errorText(error));
    }
  };

  const notify = (message: MessageDto) => {
    if (message.sender.id === sessionRef.current?.user.id) return;
    if (message.chatId === activeChatRef.current) return;
    const title = message.sender.nickname || message.sender.username || 'GoPing';
    setStatus(`New message from ${title}`);
    if (typeof Notification !== 'undefined' && Notification.permission === 'granted') {
      try {
        new Notification(title, { body: message.kind === 'text' ? message.text : message.kind });
      } catch { /* ignore */ }
    }
  };

  const handleWs = (event: WsEvent) => {
    const me = sessionRef.current?.user.id || '';
    switch (event.type) {
      case 'limits': {
        const value = event.limits as LimitsDto;
        if (value) {
          setLimits(value);
          setConfig((previous) => previous ? { ...previous, limits: value } : previous);
        }
        return;
      }
      case 'message.created': {
        const message = event.message as MessageDto;
        if (!message) return;
        upsertMessage(message);
        if (message.chatId === activeChatRef.current) {
          void apiRef.current.markRead(message.chatId);
        } else {
          setChats((items) => items.map((item) => item.id === message.chatId ? {
            ...item,
            lastMessageText: message.text,
            lastMessageAt: message.createdAt,
            unreadCount: message.sender.id === me ? 0 : (item.unreadCount || 0) + 1,
          } : item));
          notify(message);
        }
        if (!chatsRef.current.some((item) => item.id === message.chatId)) void loadChats();
        return;
      }
      case 'message.edited':
        if (event.message) upsertMessage(event.message as MessageDto);
        return;
      case 'message.deleted':
        setMessages((items) => items.filter((item) => item.id !== event.messageId));
        return;
      case 'message.pinned':
        setMessages((items) => items.map((item) => {
          if (item.id !== event.messageId) return item;
          if (event.scope === 'chat' || event.actorId === me) {
            return { ...item, pinScope: event.pinned ? event.scope : null };
          }
          return item;
        }));
        return;
      case 'chat.updated': {
        const chat = event.chat as ChatDto;
        if (!chat) return;
        setChats((items) => items.some((item) => item.id === chat.id)
          ? items.map((item) => item.id === chat.id ? { ...item, ...chat } : item)
          : [...items, chat]);
        return;
      }
      case 'typing':
        if (event.chatId === activeChatRef.current && event.userId !== me) {
          setTyping((items) => ({ ...items, [event.userId as string]: true }));
          const id = event.userId as string;
          if (typingTimers.current[id]) window.clearTimeout(typingTimers.current[id]);
          typingTimers.current[id] = window.setTimeout(() => {
            setTyping((items) => ({ ...items, [id]: false }));
          }, 2500);
        }
        return;
      case 'messages.read':
        setMessages((items) => items.map((item) => (
          item.sender.id === me && Date.parse(item.createdAt) <= Date.parse(event.readAt || item.createdAt)
            ? { ...item, status: 'read' } : item
        )));
        return;
      case 'presence':
        setPresence((items) => ({ ...items, [event.userId as string]: !!event.online }));
        return;
      case 'poll.updated': {
        const poll = event.poll as PollDto;
        if (poll) setPolls((items) => ({ ...items, [poll.id]: poll }));
        return;
      }
      default:
        if (String(event.type).startsWith('call.')) {
          if (event.type === 'call.invite'
              && callManager.current
              && callManager.current.snapshot().phase !== 'idle') {
            setStatus('Missed call — you are already on another call.');
          }
          void callManager.current?.handleEvent(event);
        }
        return;
    }
  };

  const chatsRef = useRef(chats);
  chatsRef.current = chats;
  handlers.current = { handleWs, loadChats, upsertMessage };

  // Bootstrap client data whenever the active token or server changes.
  useEffect(() => {
    if (!session) {
      setChats([]);
      setMessages([]);
      setActiveChatId(null);
      activeChatRef.current = null;
      setSocketState('offline');
      return;
    }
    let cancelled = false;
    apiRef.current.setServer(session.server);
    setServerInput(session.server);
    void (async () => {
      try {
        const configResponse = await apiRef.current.config();
        if (cancelled) return;
        setConfig(configResponse);
        setLimits(configResponse.limits);
        await loadChats();
      } catch (error) {
        if (!cancelled) setStatus(errorText(error));
      }
    })();
    return () => { cancelled = true; };
  }, [session?.accessToken, session?.server]);

  // Realtime connection and call signaling.
  useEffect(() => {
    if (!session) return;
    let disposed = false;
    const manager = new CallManager(
      (payload) => {
        if (wsRef.current?.readyState === WebSocket.OPEN) {
          wsRef.current.send(JSON.stringify(payload));
        }
      },
      async () => {
        const response = await apiRef.current.rtcConfig();
        return response.iceServers || [];
      },
      setCallState,
      setLocalStream,
      setRemoteStream,
      (message) => setStatus(message),
    );
    callManager.current = manager;

    const open = () => {
      if (disposed || !sessionRef.current) return;
      setSocketState('connecting');
      const socket = new WebSocket(apiRef.current.wsUrl(sessionRef.current.accessToken));
      wsRef.current = socket;
      socket.onopen = () => setSocketState('online');
      socket.onmessage = (event) => {
        try {
          const parsed = JSON.parse(event.data) as WsEvent;
          handlers.current?.handleWs(parsed);
        } catch {
          // ignore malformed frames
        }
      };
      socket.onerror = () => socket.close();
      socket.onclose = () => {
        if (wsRef.current === socket) wsRef.current = null;
        if (disposed) return;
        setSocketState('offline');
        if (reconnectRef.current !== null) window.clearTimeout(reconnectRef.current);
        reconnectRef.current = window.setTimeout(open, 2000);
      };
    };
    open();

    return () => {
      disposed = true;
      if (reconnectRef.current !== null) window.clearTimeout(reconnectRef.current);
      try { wsRef.current?.close(); } catch { /* ignore */ }
      wsRef.current = null;
      manager.cleanup();
      callManager.current = null;
    };
  }, [session?.accessToken, session?.server]);

  useEffect(() => {
    if (!session) return;
    const heartbeat = () => void apiRef.current.heartbeat().catch(() => {});
    heartbeat();
    const timer = window.setInterval(heartbeat, 20_000);
    return () => window.clearInterval(timer);
  }, [session?.accessToken]);

  useEffect(() => {
    const element = scrollRef.current;
    if (element) element.scrollTop = element.scrollHeight;
    setShowScroll(false);
  }, [messages.length, activeChatId]);

  const updateServers = (values: string[]) => {
    setServers(values);
    saveServers(values);
  };

  const finishLogin = (next: Session) => {
    setSession(next);
    if (!servers.includes(next.server)) updateServers([...servers, next.server]);
  };

  const logout = async () => {
    await api.logout();
    setSession(null);
    setShowProfile(false);
  };

  const updateUser = (user: UserDto) => {
    setSession((previous) => previous ? { ...previous, user } : previous);
  };

  const sendText = async () => {
    const chatId = activeChatRef.current;
    if (!chatId || !draft.trim()) return;
    setStatus('');
    try {
      if (editing) {
        const updated = await api.editMessage(chatId, editing.id, draft.trim());
        upsertMessage(updated);
        setEditing(null);
      } else {
        const message = await api.sendText(chatId, draft.trim(), replyTo?.id);
        upsertMessage(message);
      }
      setDraft('');
      setReplyTo(null);
    } catch (error) {
      setStatus(errorText(error));
    }
  };

  const sendVoice = async (blob: Blob, durationSec: number) => {
    const chatId = activeChatRef.current;
    if (!chatId) return;
    setStatus('');
    try {
      const message = await api.sendVoice(chatId, blob, durationSec, replyTo?.id);
      upsertMessage(message);
      setReplyTo(null);
    } catch (error) {
      setStatus(errorText(error));
    }
  };

  const uploadFile = async (file: File) => {
    const chatId = activeChatRef.current;
    if (!chatId) return;
    setStatus('');
    if (limits && file.size > limits.maxFileBytes) {
      setStatus('File is too large.');
      return;
    }
    setUploading(true);
    setStatus('Uploading…');
    try {
      const prepared = await prepareUpload(file, 1920);
      const kind = isVideoFile(file) ? 'video' : isImageFile(file) ? 'photo' : 'file';
      const message = await api.sendMedia(chatId, prepared, kind, replyTo?.id);
      upsertMessage(message);
      setReplyTo(null);
      setStatus('');
    } catch (error) {
      setStatus(errorText(error));
    } finally {
      setUploading(false);
    }
  };

  const deleteMessage = async (message: MessageDto, forEveryone: boolean) => {
    try {
      await api.deleteMessage(message.chatId, message.id, forEveryone);
      setMessages((items) => items.filter((item) => item.id !== message.id));
    } catch (error) {
      setStatus(errorText(error));
    }
  };

  const pinMessage = async (message: MessageDto, scope: 'me' | 'chat', pinned: boolean) => {
    try {
      await api.pinMessage(message.chatId, message.id, scope, pinned);
      upsertMessage({ ...message, pinScope: pinned ? scope : null });
      if (message.chatId === activeChatRef.current) {
        const response = await api.pins(message.chatId);
        setPins(response.items || []);
      }
    } catch (error) {
      setStatus(errorText(error));
    }
  };

  const forwardMessage = async (targetChatId: string) => {
    if (!forwarding) return;
    try {
      await api.forwardMessage(targetChatId, forwarding.chatId, forwarding.id);
      setForwarding(null);
      setStatus('Message forwarded.');
      await loadChats();
    } catch (error) {
      setStatus(errorText(error));
    }
  };

  const searchUsers = async () => {
    if (!userQuery.trim()) {
      setSearchResults([]);
      return;
    }
    try {
      const response = await api.searchUsers(userQuery.trim());
      setSearchResults(response.users || []);
    } catch (error) {
      setStatus(errorText(error));
    }
  };

  const createChat = async (username: string) => {
    try {
      const chat = await api.createChat(username);
      await loadChats();
      await selectChat(chat.id);
      setSearchResults([]);
      setUserQuery('');
    } catch (error) {
      setStatus(errorText(error));
    }
  };

  const notifyTyping = () => {
    const chatId = activeChatRef.current;
    if (chatId) void api.sendTyping(chatId).catch(() => {});
  };

  const startCall = (withVideo: boolean) => {
    if (!activeChat?.peerUserId) {
      setStatus('Calls are only available in direct chats.');
      return;
    }
    void callManager.current?.startOutgoing(activeChat.id, activeChat.peerUserId, withVideo);
  };

  const changeServer = () => {
    const normalized = serverInput.trim().replace(/\/+$/, '') || DEFAULT_SERVER;
    if (!servers.includes(normalized)) updateServers([...servers, normalized]);
    api.setServer(normalized);
    setStatus('Server saved. Sign out to switch accounts between servers.');
  };

  const clearCache = () => {
    for (let i = localStorage.length - 1; i >= 0; i--) {
      const key = localStorage.key(i);
      if (key?.startsWith('goping.voice.')) localStorage.removeItem(key);
    }
    setStatus('Voice cache cleared.');
  };

  if (!session) {
    return (
      <LoginScreen
        api={api}
        servers={servers}
        onServersChange={updateServers}
        onLoggedIn={finishLogin}
      />
    );
  }

  const maxVoiceSeconds = limits?.maxVoiceSeconds || config?.limits.maxVoiceSeconds || 300;
  const allowDeleteOthers = config?.allowDeleteOthersMessages ?? true;

  return (
    <div className="app-shell">
      <div className="app-titlebar">
        <div className="brand small"><span className="brand-mark"><Icon name="logo" size={18} /></span><b>GoPing</b></div>
        <div className="titlebar-right">
          <button
            className="icon-button"
            title={theme === 'dark' ? 'Light theme' : 'Dark theme'}
            aria-label={theme === 'dark' ? 'Light theme' : 'Dark theme'}
            onClick={() => setTheme((value) => value === 'dark' ? 'light' : 'dark')}
          >
            <Icon name={theme === 'dark' ? 'sun' : 'moon'} size={17} />
          </button>
          <button
            className="titlebar-avatar"
            title="Profile"
            onClick={() => setShowProfile(true)}
          >
            {(session.user.nickname || session.user.username || '?')[0]?.toUpperCase()}
          </button>
        </div>
      </div>
      <aside className="sidebar">
        <div className="sidebar-head">
          <div className="brand small"><span className="brand-mark"><Icon name="logo" size={18} /></span><b>GoPing</b></div>
          <button className="icon-button" title="Profile" onClick={() => setShowProfile(true)}>
            <Icon name="user" size={18} />
          </button>
        </div>

        <div className="search-row">
          <input
            placeholder="Find user"
            value={userQuery}
            onChange={(e) => setUserQuery(e.target.value)}
            onKeyDown={(e) => { if (e.key === 'Enter') void searchUsers(); }}
          />
          <button onClick={() => void searchUsers()} aria-label="Search users"><Icon name="search" size={17} /></button>
        </div>
        {searchResults.length > 0 && (
          <div className="search-results">
            {searchResults.map((user) => (
              <button key={user.id} onClick={() => void createChat(user.username)}>
                <b>{user.nickname}</b><small>@{user.username}</small>
              </button>
            ))}
          </div>
        )}

        <label className="chat-filter">
          <Icon name="search" size={14} />
          <input
            placeholder="Filter chats"
            value={chatFilter}
            onChange={(e) => setChatFilter(e.target.value)}
          />
        </label>

        <div className="chat-list">
          {chats.filter((chat) => {
            const query = chatFilter.trim().toLowerCase();
            if (!query) return true;
            return `${chat.title || ''} ${chat.username || ''} ${chat.lastMessageText || ''}`
              .toLowerCase().includes(query);
          }).map((chat) => (
            <button
              key={chat.id}
              className={`chat-item ${chat.id === activeChatId ? 'active' : ''}`}
              onClick={() => void selectChat(chat.id)}
            >
              <span className="avatar">
                {chat.avatarUrl
                  ? <img src={api.mediaUrl(chat.avatarUrl)} alt="" />
                  : (chat.title || chat.username || '?')[0]?.toUpperCase()}
              </span>
              <span className="chat-copy">
                <b>{chat.title || chat.username || 'Chat'}</b>
                <small>{chat.lastMessageText || (chat.kind === 'favorites' ? 'Saved messages' : 'No messages yet')}</small>
              </span>
              <span className="chat-side">
                {chat.kind !== 'favorites' && (
                  <i className={presence[chat.peerUserId || ''] || chat.peerOnline ? 'dot online' : 'dot'} />
                )}
                {(chat.unreadCount || 0) > 0 && <em>{chat.unreadCount}</em>}
              </span>
            </button>
          ))}
        </div>

        <div className="sidebar-foot">
          <div className={`connection ${socketState}`}>
            <i /> {socketState === 'online' ? 'Connected' : socketState === 'connecting' ? 'Connecting…' : 'Offline'}
          </div>
          <div className="row">
            <input value={serverInput} onChange={(e) => setServerInput(e.target.value)} />
            <button onClick={changeServer}>Set</button>
          </div>
          <div className="row">
            <button onClick={() => setShowAdmin(true)}><Icon name="shield" size={15} /> Admin</button>
            <button onClick={clearCache}><Icon name="refresh" size={15} /> Clear cache</button>
          </div>
        </div>
      </aside>

      <main className="chat-area">
        <header className="chat-header">
          <div>
            <h2>{peerName}</h2>
            <small>
              {activeChat?.kind === 'favorites'
                ? 'Saved messages'
                : (presence[activeChat?.peerUserId || ''] || activeChat?.peerOnline) ? 'Online' : 'Offline'}
              {typing[activeChat?.peerUserId || ''] && ' · typing…'}
            </small>
          </div>
          <div className="row">
            <button title="Audio call" aria-label="Audio call" onClick={() => startCall(false)}><Icon name="phone" size={18} /></button>
            <button title="Video call" aria-label="Video call" onClick={() => startCall(true)}><Icon name="video" size={18} /></button>
          </div>
        </header>

        {pins.length > 0 && (
          <div className="pin-bar">
            <Icon name="pin" size={14} /> {pins.slice(-3).map((pin) => (
              <button key={pin.id} onClick={() => setReplyTo(pin)}>
                {pin.sender.nickname}: {pin.kind === 'text' ? pin.text : pin.kind}
              </button>
            ))}
          </div>
        )}

        {status && <div className="status-line" onClick={() => setStatus('')}>{status}</div>}

        <div className="messages-wrap">
        <div
          className="messages"
          ref={scrollRef}
          onScroll={(e) => {
            const element = e.currentTarget;
            setShowScroll(element.scrollHeight - element.scrollTop - element.clientHeight > 120);
          }}
        >
          {messages.length === 0 && <div className="empty-chat">No messages yet. Say hello.</div>}
          {messages.map((message, index) => {
            const previous = messages[index - 1];
            const needsDay = !previous
              || formatDay(previous.createdAt) !== formatDay(message.createdAt);
            return (
              <div key={message.id} className="message-group">
                {needsDay && <div className="day-separator">{formatDay(message.createdAt)}</div>}
                <MessageView
                  api={api}
                  message={message}
                  meId={meId}
                  allowDeleteOthers={allowDeleteOthers}
                  pollOverride={polls[message.id] || polls[parsePollId(message.text)]}
                  onOpenMedia={(url, fileName, kind) => setPreview({ url, fileName, kind })}
                  onReply={setReplyTo}
                  onEdit={(item) => { setEditing(item); setDraft(item.text); }}
                  onDelete={(item, everyone) => void deleteMessage(item, everyone)}
                  onPin={(item, scope, pinned) => void pinMessage(item, scope, pinned)}
                  onForward={setForwarding}
                  onVoted={(poll) => setPolls((items) => ({ ...items, [poll.id]: poll }))}
                />
              </div>
            );
          })}
        </div>
        {showScroll && (
          <button
            className="scroll-bottom"
            title="Scroll to latest"
            onClick={() => {
              const element = scrollRef.current;
              if (element) element.scrollTop = element.scrollHeight;
              setShowScroll(false);
            }}
          >
            <Icon name="arrowDown" size={18} />
          </button>
        )}
        </div>

        <div className="composer">
          {replyTo && (
            <div className="composer-chip">
              Replying to {replyTo.sender.nickname || 'message'}
              <button onClick={() => setReplyTo(null)} aria-label="Cancel reply"><Icon name="close" size={14} /></button>
            </div>
          )}
          {editing && (
            <div className="composer-chip">
              Editing message
              <button onClick={() => { setEditing(null); setDraft(''); }} aria-label="Cancel edit"><Icon name="close" size={14} /></button>
            </div>
          )}
          <div className="composer-row">
            <div className="composer-tools">
              <label className={`attach-button ${uploading ? 'busy' : ''}`} title={uploading ? 'Uploading…' : 'Attach file'}>
                <Icon name={uploading ? 'refresh' : 'paperclip'} size={19} className={uploading ? 'spin' : ''} />
                <input
                  type="file"
                  hidden
                  onChange={(e) => {
                    const file = e.target.files?.[0];
                    if (file) void uploadFile(file);
                    e.target.value = '';
                  }}
                />
              </label>
              <VoiceRecorder maxSeconds={maxVoiceSeconds} onSend={(blob, duration) => void sendVoice(blob, duration)} />
              <PollComposer
                api={api}
                chatId={activeChatId}
                onCreated={(poll) => setPolls((items) => ({ ...items, [poll.id]: poll }))}
                onError={setStatus}
              />
              <EmojiPicker onPick={(emoji) => setDraft((value) => value + emoji)} />
            </div>
            <textarea
              value={draft}
              rows={2}
              placeholder="Write a message…"
              onChange={(e) => setDraft(e.target.value)}
              onKeyDown={(e) => {
                if (e.key === 'Enter' && !e.shiftKey) {
                  e.preventDefault();
                  void sendText();
                  notifyTyping();
                }
              }}
            />
            <button
              className="primary send"
              disabled={!activeChatId || (!draft.trim() && !editing)}
              onClick={() => void sendText()}
            >
              <Icon name="send" size={16} /> <span>Send</span>
            </button>
          </div>
        </div>
      </main>

      <CallOverlay
        state={callState}
        localStream={localStream}
        remoteStream={remoteStream}
        peerName={callPeerName}
        onAccept={() => void callManager.current?.accept()}
        onReject={() => callManager.current?.reject()}
        onEnd={() => callManager.current?.end()}
        onToggleMute={() => callManager.current?.toggleMute()}
        onToggleDeafen={() => callManager.current?.toggleDeafen()}
        onToggleScreen={() => void callManager.current?.toggleScreenShare()}
      />

      {preview && (
        <MediaPreview
          url={preview.url}
          fileName={preview.fileName}
          kind={preview.kind}
          onClose={() => setPreview(null)}
        />
      )}

      {showProfile && (
        <ProfilePanel
          api={api}
          user={session.user}
          onUser={updateUser}
          onLogout={() => void logout()}
          onClose={() => setShowProfile(false)}
        />
      )}

      {showAdmin && (
        <AdminPanel
          api={api}
          secret={adminSecret}
          onSecretChange={setAdminSecret}
          onLimits={setLimits}
          onClose={() => setShowAdmin(false)}
        />
      )}

      {forwarding && (
        <div className="modal-backdrop" onMouseDown={() => setForwarding(null)}>
          <div className="chat-picker" onMouseDown={(e) => e.stopPropagation()}>
            <header><b>Forward to</b><button onClick={() => setForwarding(null)} aria-label="Close"><Icon name="close" size={16} /></button></header>
            {chats.map((chat) => (
              <button key={chat.id} onClick={() => void forwardMessage(chat.id)}>
                {chat.title || chat.username || 'Chat'}
              </button>
            ))}
          </div>
        </div>
      )}
    </div>
  );
}

function parsePollId(text: string): string {
  try {
    const value = JSON.parse(text);
    return (value && (value.pollId || value.id)) || '';
  } catch {
    return '';
  }
}

function errorText(error: unknown): string {
  if (error instanceof ApiError) return error.message;
  return error instanceof Error ? error.message : String(error);
}

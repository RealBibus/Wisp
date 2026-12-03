import { useEffect, useRef, useState } from 'react';
import type { CSSProperties, PointerEvent as ReactPointerEvent } from 'react';
import {
  ApiClient, ApiError, DEFAULT_SERVER, loadServers, loadSession, saveServers,
} from './api';
import { CallManager, type CallState, type CallStats, type ScreenShareOptions } from './calls';
import type {
  ChatDto, ClientConfigDto, LimitsDto, MessageDto, PollDto, Session, UserDto, WsEvent,
} from './types';
import {
  formatDay, isImageFile, isVideoFile, prepareUpload,
} from './utils';
import { AdminPanel } from './components/AdminPanel';
import { CallOverlay } from './components/CallOverlay';
import { EmojiPicker } from './components/EmojiPicker';
import { Glyph } from './components/Icon';
import { PollComposer } from './components/PollComposer';
import { SettingsPanel } from './components/SettingsPanel';
import { LoginScreen } from './components/LoginScreen';
import { MediaPreview } from './components/MediaPreview';
import { MessageView } from './components/MessageView';
import { ProfilePanel } from './components/ProfilePanel';
import { VoiceRecorder } from './components/VoiceRecorder';

/** Short chat-list label for non-text messages instead of the raw payload. */
const lastMessagePreview = (message: MessageDto): string => {
  switch (message.kind) {
    case 'photo': return 'Photo';
    case 'video': return 'Video';
    case 'file': return 'File';
    case 'voice': return 'Voice message';
    default: return message.text;
  }
};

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
  const [chatBg, setChatBg] = useState<string>(() => {
    try { return localStorage.getItem('goping.chatBg') || ''; }
    catch { return ''; }
  });  const [chatBgDim, setChatBgDim] = useState<number>(() => {
    try {
      const stored = localStorage.getItem('goping.chatBgDim');
      const raw = stored === null ? 0.18 : Number(stored);
      return Number.isFinite(raw) ? Math.min(0.8, Math.max(0, raw)) : 0.18;
    } catch { return 0.18; }
  });
  const [chatBgBlur, setChatBgBlur] = useState<number>(() => {
    try {
      const stored = localStorage.getItem('goping.chatBgBlur');
      if (stored === null) return 0;
      if (stored === '1') return 16;
      const raw = Number(stored);
      return Number.isFinite(raw) ? Math.min(40, Math.max(0, raw)) : 0;
    } catch { return 0; }
  });
  const [chatBgMotion, setChatBgMotion] = useState<boolean>(() => {
    try { return localStorage.getItem('goping.chatBgMotion') !== '0'; } catch { return true; }
  });
  const chatBgRef = useRef<HTMLDivElement | null>(null);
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
  const [showSettings, setShowSettings] = useState(false);
  const [showPeer, setShowPeer] = useState(false);
  const [showConsole, setShowConsole] = useState(false);
  const [chatListWidth, setChatListWidth] = useState(226);
  const [notifications, setNotifications] = useState<Array<{ id: string; title: string; body: string; chatId?: string }>>([]);
  const [adminSecret, setAdminSecret] = useState('');
  const [callState, setCallState] = useState<CallState>({
    phase: 'idle', withVideo: false, muted: false, deafened: false, screenSharing: false,
  });
  const [localStream, setLocalStream] = useState<MediaStream | null>(null);
  const [remoteStream, setRemoteStream] = useState<MediaStream | null>(null);
  const [callStats, setCallStats] = useState<CallStats | null>(null);
  const [showConnectionFailure, setShowConnectionFailure] = useState(false);
  const [failureSize, setFailureSize] = useState({ width: 420, height: 230 });
  const [permission, setPermission] = useState<{ title: string; body: string } | null>(null);
  const [showScreenPicker, setShowScreenPicker] = useState(false);
  const [screenPick, setScreenPick] = useState('');
  const [shareSettings, setShareSettings] = useState<ScreenShareOptions>({ quality: 'HD', fps: 30 });
  const [consoleLines, setConsoleLines] = useState<string[]>([]);
  const [themeOverlay, setThemeOverlay] = useState(false);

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
  const permissionResolver = useRef<((allowed: boolean) => void) | null>(null);
  const reconnectNow = useRef<(() => void) | null>(null);
  const themeTimer = useRef<number | null>(null);

  const meId = session?.user.id || '';
  const activeChat = chats.find((chat) => chat.id === activeChatId) || null;
  const peerName = activeChat?.title || activeChat?.username || 'Chat';
  const callChat = chats.find((chat) => chat.id === callState.chatId) || null;
  const callPeerName = callChat?.title || callChat?.username || (callState.peerId ? 'GoPing call' : peerName);

  const appendConsole = (line: string) => {
    const stamp = new Date().toLocaleTimeString();
    setConsoleLines((items) => [...items.slice(-499), `${stamp}  ${line}`]);
  };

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

  useEffect(() => {
    if (status) appendConsole(status);
    // appendConsole only uses a state setter, so this effect tracks status alone.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [status]);

  useEffect(() => {
    if (callState.phase === 'idle') setCallStats(null);
  }, [callState.phase]);

  useEffect(() => () => {
    if (themeTimer.current !== null) window.clearTimeout(themeTimer.current);
  }, []);

  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key !== 'Escape') return;
      if (permission) { resolvePermission(false); return; }
      if (showScreenPicker) { setShowScreenPicker(false); return; }
      if (showConnectionFailure) { setShowConnectionFailure(false); return; }
      if (preview) { setPreview(null); return; }
      if (forwarding) { setForwarding(null); return; }
      if (showAdmin) { setShowAdmin(false); return; }
      if (showSettings) { setShowSettings(false); return; }
      if (showProfile) { setShowProfile(false); return; }
      if (showPeer) { setShowPeer(false); return; }
      if (showConsole) { setShowConsole(false); return; }
      if (activeChatRef.current) {
        activeChatRef.current = null;
        setActiveChatId(null);
        setMessages([]);
        setPins([]);
        setReplyTo(null);
        setEditing(null);
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [permission, preview, forwarding, showAdmin, showSettings, showProfile, showPeer, showConsole, showScreenPicker, showConnectionFailure]);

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
      setChats(response.items || []);
    } catch (error) {
      setStatus(errorText(error));
    }
  };

  const notify = (message: MessageDto) => {
    if (message.sender.id === sessionRef.current?.user.id) return;
    if (message.chatId === activeChatRef.current) return;
    const title = message.sender.nickname || message.sender.username || 'GoPing';
    setStatus(`New message from ${title}`);
    const id = `${Date.now()}-${message.id}`;
    setNotifications((items) => [...items.slice(-3), { id, title, body: message.kind === 'text' ? message.text : message.kind, chatId: message.chatId }]);
    window.setTimeout(() => {
      setNotifications((items) => items.filter((item) => item.id !== id));
    }, 4000);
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
            lastMessageText: lastMessagePreview(message),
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
    let attempts = 0;
    let failed = false;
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
      (message) => { setStatus(message); appendConsole('call: ' + message); },
      setCallStats,
    );
    callManager.current = manager;

    const open = () => {
      if (disposed || !sessionRef.current || failed) return;
      setSocketState('connecting');
      const socket = new WebSocket(apiRef.current.wsUrl(sessionRef.current.accessToken));
      wsRef.current = socket;
      socket.onopen = () => {
        attempts = 0;
        setSocketState('online');
        setShowConnectionFailure(false);
        appendConsole(`Realtime: connected (attempt ${attempts + 1})`);
      };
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
        if (disposed || failed) return;
        attempts += 1;
        appendConsole(`Realtime: reconnecting (attempt ${attempts} of 5)`);
        if (attempts >= 5) {
          failed = true;
          setSocketState('offline');
          setShowConnectionFailure(true);
          return;
        }
        setSocketState('connecting');
        if (reconnectRef.current !== null) window.clearTimeout(reconnectRef.current);
        reconnectRef.current = window.setTimeout(open, 2000);
      };
    };
    reconnectNow.current = () => {
      attempts = 0;
      failed = false;
      setShowConnectionFailure(false);
      setSocketState('connecting');
      if (reconnectRef.current !== null) window.clearTimeout(reconnectRef.current);
      open();
    };
    open();

    return () => {
      disposed = true;
      reconnectNow.current = null;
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
    resolvePermission(false);
    setSession(null);
    setShowProfile(false);
    setShowSettings(false);
    setShowPeer(false);
  };

  const updateUser = (user: UserDto) => {
    const previous = sessionRef.current;
    if (!previous) return;
    api.setSession({ ...previous, user });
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
    if (!chatId || !sessionRef.current) return;
    setStatus('');
    if (limits && file.size > limits.maxFileBytes) {
      setStatus('File is too large.');
      return;
    }
    const kind = isVideoFile(file) ? 'video' : isImageFile(file) ? 'photo' : 'file';
    const localUrl = URL.createObjectURL(file);
    const pendingId = `pending-${Date.now()}-${Math.random().toString(36).slice(2, 8)}`;
    const pending: MessageDto = {
      id: pendingId,
      chatId,
      sender: sessionRef.current.user,
      text: JSON.stringify({ url: localUrl, fileName: file.name, sizeBytes: file.size, mime: file.type || undefined }),
      kind,
      createdAt: new Date().toISOString(),
      status: 'uploading',
      pending: true,
      progress: 0,
    };
    upsertMessage(pending);
    setUploading(true);
    try {
      const prepared = await prepareUpload(file, 1920);
      const message = await api.sendMedia(chatId, prepared, kind, replyTo?.id, (value) => {
        upsertMessage({ ...pending, progress: Math.max(0, Math.min(1, value)) });
      });
      setMessages((items) => items.filter((item) => item.id !== pendingId));
      upsertMessage(message);
      setReplyTo(null);
      setStatus('');
    } catch (error) {
      setMessages((items) => items.filter((item) => item.id !== pendingId));
      setStatus(errorText(error));
    } finally {
      URL.revokeObjectURL(localUrl);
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

  const requestPermission = (title: string, body: string): Promise<boolean> => new Promise((resolve) => {
    permissionResolver.current?.(false);
    permissionResolver.current = resolve;
    setPermission({ title, body });
  });

  const resolvePermission = (allowed: boolean) => {
    permissionResolver.current?.(allowed);
    permissionResolver.current = null;
    setPermission(null);
  };

  const startCall = async (withVideo: boolean) => {
    if (!activeChat?.peerUserId) {
      setStatus('Calls are only available in direct chats.');
      return;
    }
    const allowed = await requestPermission(
      'Microphone access',
      'GoPing needs access to your microphone to start a voice call. Your audio is sent peer-to-peer.',
    );
    if (!allowed) return;
    void callManager.current?.startOutgoing(activeChat.id, activeChat.peerUserId, withVideo);
  };

  const acceptCall = async () => {
    const allowed = await requestPermission(
      'Microphone access',
      'GoPing needs access to your microphone to accept this call. Your audio is sent peer-to-peer.',
    );
    if (!allowed) return;
    void callManager.current?.accept();
  };

  const chooseScreen = (options: ScreenShareOptions) => {
    setShareSettings(options);
    setScreenPick('');
    setShowScreenPicker(true);
  };

  const shareScreen = async () => {
    setShowScreenPicker(false);
    if (callManager.current?.snapshot().screenSharing) callManager.current.toggleScreenShare();
    await callManager.current?.toggleScreenShare(shareSettings);
  };

  const stopScreenShare = () => {
    setShowScreenPicker(false);
    void callManager.current?.toggleScreenShare();
  };

  const toggleTheme = () => {
    if (themeTimer.current !== null) window.clearTimeout(themeTimer.current);
    setThemeOverlay(true);
    setTheme((value) => value === 'dark' ? 'light' : 'dark');
    themeTimer.current = window.setTimeout(() => setThemeOverlay(false), 420);
  };

  const changeServer = () => {
    const normalized = serverInput.trim().replace(/\/+$/, '') || DEFAULT_SERVER;
    if (!servers.includes(normalized)) updateServers([...servers, normalized]);
    api.setServer(normalized);
    setStatus('Server saved. Sign out to switch accounts between servers.');
  };

  const activateServer = (value: string) => {
    const normalized = value.trim().replace(/\/+$/, '') || DEFAULT_SERVER;
    setServerInput(normalized);
    api.setServer(normalized);
    setStatus(`Active server: ${normalized}. Sign out to switch accounts between servers.`);
  };

  const changeChatBg = (value: string) => {
    setChatBg(value);
    try { localStorage.setItem('goping.chatBg', value); } catch { /* private mode */ }
  };

  const changeChatBgDim = (value: number) => {
    const next = Math.min(0.8, Math.max(0, value));
    setChatBgDim(next);
    try { localStorage.setItem('goping.chatBgDim', String(next)); } catch { /* private mode */ }
  };

  const changeChatBgBlur = (value: number) => {
    const next = Math.min(40, Math.max(0, value));
    setChatBgBlur(next);
    try { localStorage.setItem('goping.chatBgBlur', String(next)); } catch { /* private mode */ }
  };

  const changeChatBgMotion = (value: boolean) => {
    setChatBgMotion(value);
    try { localStorage.setItem('goping.chatBgMotion', value ? '1' : '0'); } catch { /* private mode */ }
    if (!value) {
      const node = chatBgRef.current;
      node?.style.setProperty('--bg-x', '0px');
      node?.style.setProperty('--bg-y', '0px');
    }
  };

  const moveChatBg = (event: ReactPointerEvent<HTMLElement>) => {
    if (!chatBgMotion || !chatBg) return;
    const node = chatBgRef.current;
    if (!node) return;
    const rect = event.currentTarget.getBoundingClientRect();
    if (rect.width < 40 || rect.height < 40) return;
    const nx = Math.max(-1, Math.min(1, ((event.clientX - rect.left) / rect.width - 0.5) * 2));
    const ny = Math.max(-1, Math.min(1, ((event.clientY - rect.top) / rect.height - 0.5) * 2));
    node.style.setProperty('--bg-x', `${-nx * 16}px`);
    node.style.setProperty('--bg-y', `${-ny * 12}px`);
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
  const favoritesChat = chats.find((chat) => chat.kind === 'favorites');
  const statusTitle = socketState === 'online' ? 'Chats · connected'
    : socketState === 'connecting' ? 'Chats · reconnecting' : 'Chats · error';
  const connectionText = socketState === 'online' ? 'Connected' : socketState === 'connecting' ? 'Connecting…' : 'Offline';
  const chatInitial = (value: string) => (value || '?')[0]?.toUpperCase() || '?';
  const avatarNode = (displayUrl: string | null | undefined, rawUrl: string | null | undefined, initials: string) => {
    const url = displayUrl || rawUrl;
    return url ? <img src={api.mediaUrl(url)} alt="" /> : chatInitial(initials);
  };

  return (
    <div className="desktop-root">
      <div className="desktop-window">
        <div className="wpf-titlebar">
          <div className="wpf-title-brand">
            <span className="wpf-logo-tile">G</span>
            <span>GoPing</span>
          </div>
          <div className="wpf-title-actions">
            <button className="wpf-title-avatar" title="Profile" onClick={() => { setShowProfile(true); setShowSettings(false); setShowPeer(false); }}>
              {avatarNode(session.user.avatarDisplayUrl, session.user.avatarUrl, session.user.nickname || session.user.username || '')}
            </button>
          </div>
        </div>

        <div className="desktop-body">
          <div className={`wpf-main-grid ${showPeer ? 'peer-open' : ''}`}>
            <div className="wpf-chat-panel">
              {showProfile ? (
                <ProfilePanel
                  api={api}
                  user={session.user}
                  onUser={updateUser}
                  onLogout={() => void logout()}
                  onClose={() => setShowProfile(false)}
                />
              ) : showSettings ? (
                <SettingsPanel
                  api={api}
                  servers={servers}
                  serverInput={serverInput}
                  activeServer={api.server}
                  limits={limits}
                  adminSecret={adminSecret}
                  onServerInput={setServerInput}
                  onServersChange={updateServers}
                  onActivateServer={activateServer}
                  onLimits={setLimits}
                  onAdmin={() => setShowAdmin(true)}
                  onClearCache={clearCache}
                  chatBg={chatBg}
                  onChatBg={changeChatBg}
                  chatBgDim={chatBgDim}
                  onChatBgDim={changeChatBgDim}
                  chatBgBlur={chatBgBlur}
                  onChatBgBlur={changeChatBgBlur}
                  chatBgMotion={chatBgMotion}
                  onChatBgMotion={changeChatBgMotion}
                  onClose={() => setShowSettings(false)}
                />
              ) : (
                <div className="wpf-chat-columns" style={{ gridTemplateColumns: `${chatListWidth}px 6px minmax(360px, 1fr)` }}>
                  <aside className="wpf-chat-list-column">
                    <div className="wpf-chat-list-grid">
                      <div className="wpf-chat-list-head">
                        <div className="wpf-chats-title" title={socketState === 'offline' ? 'Connection unavailable' : undefined}>{statusTitle}</div>
                        <div className="wpf-search-field">
                          <Glyph code="\uE721" size={12} className="search-glyph" />
                          <input
                            value={userQuery}
                            onChange={(e) => { setUserQuery(e.target.value); if (!e.target.value) setSearchResults([]); }}
                            onKeyDown={(e) => { if (e.key === 'Enter') void searchUsers(); }}
                            onFocus={() => setUserQuery((value) => value)}
                          />
                        </div>
                        {(userQuery.trim() || searchResults.length > 0) && (
                          <div className="wpf-search-filters">
                            <button className="wpf-filter selected" onClick={() => { setChatFilter(''); setSearchResults([]); setUserQuery(''); }}>My chats</button>
                            <button className="wpf-filter" onClick={() => void searchUsers()}>Global</button>
                          </div>
                        )}
                      </div>

                      {searchResults.length > 0 ? (
                        <div className="wpf-global-results">
                          {searchResults.map((user) => (
                            <button key={user.id} onClick={() => void createChat(user.username)}>
                              <span className="global-avatar">{avatarNode(user.avatarDisplayUrl, user.avatarUrl, user.nickname || user.username)}</span>
                              <span className="global-copy">
                                <span><i>@</i><b>{user.username}</b></span>
                                <small>{user.nickname}</small>
                              </span>
                            </button>
                          ))}
                        </div>
                      ) : (
                        <>
                          {favoritesChat && (
                            <button className="wpf-favorites-row" onClick={() => void selectChat(favoritesChat.id)}>
                              <span className="favorites-avatar">
                                {favoritesChat.avatarDisplayUrl || favoritesChat.avatarUrl ? (
                                  <img src={api.mediaUrl(favoritesChat.avatarDisplayUrl || favoritesChat.avatarUrl!)} alt="" />
                                ) : (
                                  <svg viewBox="0 0 24 24" width="16" height="16" aria-hidden="true">
                                    <path fill="currentColor" d="M7 3h10a2 2 0 0 1 2 2v16l-7-4.2L5 21V5a2 2 0 0 1 2-2z" />
                                  </svg>
                                )}
                              </span>
                              <span className="wpf-chat-copy">
                                <b>Favorites</b>
                                <small>{favoritesChat.lastMessageText || 'No messages yet'}</small>
                              </span>
                            </button>
                          )}
                          <div className="wpf-chat-list">
                            {chats.filter((chat) => chat.kind !== 'favorites' && `${chat.title || ''} ${chat.username || ''} ${chat.lastMessageText || ''}`.toLowerCase().includes(chatFilter.trim().toLowerCase())).map((chat) => (
                              <button
                                key={chat.id}
                                className={`wpf-chat-item ${chat.id === activeChatId ? 'selected' : ''}`}
                                onClick={() => { void selectChat(chat.id); setShowPeer(false); }}
                              >
                                <span className="wpf-select-bar" />
                                <span className="wpf-chat-avatar">
                                  {avatarNode(chat.avatarDisplayUrl, chat.avatarUrl, chat.title || chat.username || '')}
                                  {chat.kind !== 'favorites' && <i className={presence[chat.peerUserId || ''] || chat.peerOnline ? 'presence-dot online' : 'presence-dot'} />}
                                </span>
                                <span className="wpf-chat-copy">
                                  <b>{chat.title || chat.username || 'Chat'}</b>
                                  {typing[chat.peerUserId || ''] ? <small className="typing">typing…</small> : (
                                    <small>
                                      {/^(Photo|Video|File)$/.test(chat.lastMessageText || '') && (
                                        <Glyph code={chat.lastMessageText === 'Video' ? '\uE714' : chat.lastMessageText === 'File' ? '\uE8E5' : '\uE91B'} size={11} />
                                      )}
                                      {' '}{chat.lastMessageText || 'No messages yet'}
                                    </small>
                                  )}
                                </span>
                                {(chat.unreadCount || 0) > 0 && <span className="wpf-unread">{chat.unreadCount}</span>}
                              </button>
                            ))}
                          </div>
                        </>
                      )}
                      <div className="wpf-chat-list-footer" />
                    </div>
                  </aside>

                  <div
                    className="wpf-splitter"
                    title="Resize"
                    onPointerDown={(event) => {
                      event.currentTarget.setPointerCapture(event.pointerId);
                      const startX = event.clientX;
                      const startWidth = chatListWidth;
                      const move = (next: PointerEvent) => {
                        setChatListWidth(Math.max(170, Math.min(340, startWidth + next.clientX - startX)));
                      };
                      const up = () => {
                        window.removeEventListener('pointermove', move);
                        window.removeEventListener('pointerup', up);
                      };
                      window.addEventListener('pointermove', move);
                      window.addEventListener('pointerup', up);
                    }}
                  />

                  <main className="wpf-thread-column" onPointerMove={moveChatBg}>
                    <div
                      ref={chatBgRef}
                      className="wpf-chat-bg"
                      aria-hidden="true"
                      data-on={chatBg ? '1' : '0'}
                      style={chatBg ? {
                        backgroundImage: `url(/backgrounds/messenger-bg-${chatBg}.png)`,
                        '--bg-dim': String(chatBgDim),
                        '--bg-blur': `${chatBgBlur}px`,
                      } as CSSProperties : undefined}
                    />
                    {activeChat ? (
                      <div className="wpf-thread-panel">
                        <header className="wpf-thread-header">
                          <button
                            className="wpf-thread-avatar-button"
                            title="View profile"
                            onClick={() => setShowPeer(true)}
                          >
                            <span className="wpf-thread-avatar">
                              {avatarNode(activeChat.avatarDisplayUrl, activeChat.avatarUrl, peerName)}
                            </span>
                          </button>
                          <div className="wpf-thread-copy">
                            <button className="wpf-thread-title" onClick={() => setShowPeer(true)}>{peerName}</button>
                            <div className="wpf-thread-status">
                              {activeChat.kind === 'favorites' ? 'Saved messages'
                                : presence[activeChat.peerUserId || ''] || activeChat.peerOnline ? 'Online' : 'Offline'}
                              {typing[activeChat.peerUserId || ''] && ' · typing…'}
                              {status && ` · ${status}`}
                            </div>
                          </div>
                          {activeChat.peerUserId && (
                            <button className="wpf-title-button wpf-call-button" title="Voice call" onClick={() => startCall(false)}>
                              <Glyph code="\uE717" size={17} />
                            </button>
                          )}
                        </header>

                        {pins.length > 0 && (
                          <div className="wpf-pinned-bar">
                            <Glyph code="\uE718" size={12} className="accent" />
                            <div className="wpf-pinned-list">
                              {pins.map((pin) => (
                                <button key={pin.id} title={pin.text} onClick={() => setReplyTo(pin)}>
                                  <b>{pin.sender.nickname}</b>: {pin.kind === 'text' ? pin.text : pin.kind}
                                </button>
                              ))}
                            </div>
                          </div>
                        )}

                        <div className="wpf-messages-wrap">
                          <div
                            className="wpf-messages-scroll"
                            ref={scrollRef}
                            onScroll={(e) => {
                              const element = e.currentTarget;
                              setShowScroll(element.scrollHeight - element.scrollTop - element.clientHeight > 120);
                            }}
                          >
                            <div className="wpf-messages-panel">
                              {messages.map((message, index) => {
                                const previous = messages[index - 1];
                                const needsDay = !previous || formatDay(previous.createdAt) !== formatDay(message.createdAt);
                                return (
                                  <div key={message.id} className="wpf-message-group">
                                    {needsDay && <div className="wpf-day-separator">{formatDay(message.createdAt)}</div>}
                                    <MessageView
                                      api={api}
                                      message={message}
                                      meId={meId}
                                      chats={chats}
                                      allowDeleteOthers={allowDeleteOthers}
                                      pollOverride={polls[message.id] || polls[parsePollId(message.text)]}
                                      onOpenMedia={(url, fileName, kind) => setPreview({ url, fileName, kind })}
                                      onReply={setReplyTo}
                                      onEdit={(item) => { setEditing(item); setDraft(item.text); }}
                                      onDelete={(item, everyone) => void deleteMessage(item, everyone)}
                                      onPin={(item, scope, pinned) => void pinMessage(item, scope, pinned)}
                                      onForward={setForwarding}
                                      onForwardTo={(chatId) => void forwardMessage(chatId)}
                                      onVoted={(poll) => setPolls((items) => ({ ...items, [poll.id]: poll }))}
                                      onOpenPeer={() => setShowPeer(true)}
                                    />
                                  </div>
                                );
                              })}
                            </div>
                          </div>
                          {showScroll && (
                            <button className="wpf-scroll-bottom" title="Scroll to latest" onClick={() => {
                              const element = scrollRef.current;
                              if (element) element.scrollTop = element.scrollHeight;
                              setShowScroll(false);
                            }}>
                              <Glyph code="\uE74B" size={18} />
                            </button>
                          )}
                        </div>

                        <div className="wpf-composer">
                          {(replyTo || editing) && (
                            <div className="wpf-reply-banner">
                              <div>
                                <b>{editing ? 'Editing message' : replyTo?.sender.nickname || 'Reply'}</b>
                                <div>{editing ? draft : replyTo?.kind === 'text' ? replyTo.text : replyTo?.kind}</div>
                              </div>
                              <button
                                className="wpf-ghost small"
                                onClick={() => { setReplyTo(null); setEditing(null); setDraft(''); }}
                              >Cancel</button>
                            </div>
                          )}
                          <div className="wpf-composer-row">
                            <div className="wpf-composer-tools">
                              <label className={`wpf-composer-icon ${uploading ? 'busy' : ''}`} title={uploading ? 'Uploading…' : 'Attach photo, video or file'}>
                                <Glyph code={uploading ? '\uE72C' : '\uE898'} size={16} className={uploading ? 'spin' : ''} />
                                <input type="file" hidden onChange={(e) => {
                                  const file = e.target.files?.[0];
                                  if (file) void uploadFile(file);
                                  e.target.value = '';
                                }} />
                              </label>
                              <PollComposer
                                api={api}
                                chatId={activeChatId}
                                onCreated={(poll) => setPolls((items) => ({ ...items, [poll.id]: poll }))}
                                onError={setStatus}
                              />
                              <EmojiPicker onPick={(emoji) => setDraft((value) => value + emoji)} />
                            </div>
                            <input
                              className="wpf-message-box"
                              value={draft}
                              maxLength={4000}
                              placeholder=""
                              onChange={(e) => setDraft(e.target.value)}
                              onKeyDown={(e) => {
                                if (e.key === 'Enter') {
                                  e.preventDefault();
                                  void sendText();
                                  notifyTyping();
                                }
                              }}
                            />
                            <VoiceRecorder maxSeconds={maxVoiceSeconds} onSend={(blob, duration) => void sendVoice(blob, duration)} />
                            <button
                              className="wpf-primary wpf-send"
                              disabled={!activeChatId || (!draft.trim() && !editing)}
                              onClick={() => void sendText()}
                            >Send</button>
                          </div>
                        </div>
                      </div>
                    ) : (
                      <div className="wpf-empty-state">
                        <div className="wpf-empty-icon"><Glyph code="\uE8BD" size={20} /></div>
                        <div className="wpf-empty-title">{chats.length === 0 ? 'No chats yet' : 'Open a chat'}</div>
                        <div className="wpf-empty-text">
                          {chats.length === 0
                            ? 'Search for a friend above to start a conversation.'
                            : 'Choose a conversation on the left or search for a friend to start one.'}
                        </div>
                      </div>
                    )}
                  </main>
                </div>
              )}
            </div>

            {showPeer && activeChat && (
              <aside className="wpf-peer-panel">
                <div className="wpf-peer-header">
                  <b>Profile</b>
                  <button className="wpf-title-button wpf-title-close" title="Close profile" onClick={() => setShowPeer(false)}><Glyph code="\uE8BB" size={10} /></button>
                </div>
                <div className="wpf-peer-body">
                  <span className="wpf-peer-avatar">{avatarNode(activeChat.avatarDisplayUrl, activeChat.avatarUrl, peerName)}</span>
                  <div className="wpf-peer-nickname">{peerName}</div>
                  <div className="wpf-peer-username">@{activeChat.username || 'user'}</div>
                  <div className="wpf-peer-divider" />
                  <div className="wpf-peer-label">ABOUT</div>
                  <div className="wpf-peer-bio">
                    {activeChat.kind === 'favorites'
                      ? 'This is your Favorites. Save messages, links and photos here so you can find them later. Only you can see this chat.'
                      : 'No bio yet.'}
                  </div>
                </div>
              </aside>
            )}
          </div>

          <div className="wpf-quick-actions">
            <button className="wpf-composer-icon" title="Settings" onClick={() => { setShowSettings(true); setShowProfile(false); if (showPeer) setShowPeer(false); }}><Glyph code="\uE713" size={14} /></button>
            <button className="wpf-composer-icon" title="Console" onClick={() => setShowConsole((value) => !value)}><Glyph code="\uE9D9" size={14} /></button>
            <button className="wpf-composer-icon" title="Toggle theme" onClick={toggleTheme}>
              <Glyph code={theme === 'dark' ? '\uE706' : '\uE708'} size={14} />
            </button>
          </div>

          {showConsole && (
            <div className="wpf-console-panel">
              <pre className="wpf-console-output">{consoleLines.join('\n') || `Realtime: ${connectionText}\nServer: ${api.server}`}</pre>
            </div>
          )}
        </div>

        <div className="wpf-notification-host">
          {notifications.map((notification) => (
            <div key={notification.id} className="wpf-notification-card">
              <span className="notification-icon"><Glyph code="\uE8BD" size={16} /></span>
              <span className="notification-copy"><b>{notification.title}</b><small>{notification.body}</small></span>
              <button onClick={() => { setNotifications((items) => items.filter((item) => item.id !== notification.id)); if (notification.chatId) void selectChat(notification.chatId); }}><Glyph code="\uE8BB" size={10} /></button>
            </div>
          ))}
        </div>

        <CallOverlay
          state={callState}
          localStream={localStream}
          remoteStream={remoteStream}
          peerName={callPeerName}
          peerAvatarUrl={callChat?.avatarDisplayUrl || callChat?.avatarUrl ? api.mediaUrl(callChat?.avatarDisplayUrl || callChat?.avatarUrl) : null}
          stats={callStats}
          onAccept={() => void acceptCall()}
          onReject={() => callManager.current?.reject()}
          onEnd={() => callManager.current?.end()}
          onToggleMute={() => callManager.current?.toggleMute()}
          onToggleDeafen={() => callManager.current?.toggleDeafen()}
          onShare={chooseScreen}
          onShareStop={stopScreenShare}
        />

        {showConnectionFailure && (
          <div className="wpf-overlay wpf-connection-overlay">
            <div className="wpf-connection-card" style={{ width: failureSize.width, height: failureSize.height }}>
              <div className="wpf-connection-head">
                <b>Connection error</b>
                <button className="wpf-title-button wpf-title-close" title="Close" onClick={() => setShowConnectionFailure(false)}><Glyph code="\uE8BB" size={10} /></button>
              </div>
              <p>Could not connect to the server after 5 attempts. Check your connection and try again.</p>
              <div className="wpf-connection-actions">
                <button className="wpf-secondary" onClick={() => reconnectNow.current?.()}>Retry</button>
                <button className="wpf-primary" onClick={() => setShowConnectionFailure(false)}>Close</button>
              </div>
              <div
                className="wpf-resize-grip"
                title="Resize"
                onPointerDown={(event) => {
                  event.currentTarget.setPointerCapture(event.pointerId);
                  const startX = event.clientX;
                  const startY = event.clientY;
                  const start = failureSize;
                  const move = (next: PointerEvent) => {
                    setFailureSize({
                      width: Math.max(320, Math.min(720, start.width + next.clientX - startX)),
                      height: Math.max(180, Math.min(520, start.height + next.clientY - startY)),
                    });
                  };
                  const up = () => {
                    window.removeEventListener('pointermove', move);
                    window.removeEventListener('pointerup', up);
                  };
                  window.addEventListener('pointermove', move);
                  window.addEventListener('pointerup', up);
                }}
              >
                <svg width="16" height="16" viewBox="0 0 16 16"><path d="M3 13 L13 3 M7 13 L13 7" stroke="currentColor" strokeWidth="1" fill="none" /></svg>
              </div>
            </div>
          </div>
        )}

        {permission && (
          <div className="wpf-overlay wpf-permission-overlay">
            <div className="wpf-permission-card">
              <div className="wpf-modal-title">{permission.title}</div>
              <p>{permission.body}</p>
              <div className="wpf-modal-actions">
                <button className="wpf-secondary" onClick={() => resolvePermission(false)}>Deny</button>
                <button className="wpf-primary" onClick={() => resolvePermission(true)}>Allow</button>
              </div>
            </div>
          </div>
        )}

        {showScreenPicker && (
          <div className="wpf-overlay wpf-screen-picker-overlay">
            <div className="wpf-screen-picker-card">
              <div className="wpf-modal-title">Share your screen</div>
              <p>Choose a screen or window to share in the call.</p>
              <div className="wpf-screen-picker-list">
                <div className="wpf-picker-label">Screens</div>
                {['Screen 1'].map((item) => (
                  <button key={item} className={screenPick === item ? 'selected' : ''} onClick={() => setScreenPick(item)}>{item}</button>
                ))}
                <div className="wpf-picker-label">Windows</div>
                {['GoPing Web'].map((item) => (
                  <button key={item} className={screenPick === item ? 'selected' : ''} onClick={() => setScreenPick(item)}>{item}</button>
                ))}
              </div>
              <div className="wpf-modal-actions">
                <button className="wpf-secondary" onClick={() => setShowScreenPicker(false)}>Cancel</button>
                <button className="wpf-primary" disabled={!screenPick} onClick={() => void shareScreen()}>Share</button>
              </div>
            </div>
          </div>
        )}

        {themeOverlay && <div className={`wpf-theme-overlay ${theme}`} />}

        {preview && (
          <MediaPreview
            url={preview.url}
            fileName={preview.fileName}
            kind={preview.kind}
            onClose={() => setPreview(null)}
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
          <div className="wpf-modal-backdrop" onMouseDown={() => setForwarding(null)}>
            <div className="wpf-chat-picker" onMouseDown={(e) => e.stopPropagation()}>
              <header><b>Forward to</b><button onClick={() => setForwarding(null)}><Glyph code="\uE8BB" size={12} /></button></header>
              {chats.map((chat) => (
                <button key={chat.id} onClick={() => void forwardMessage(chat.id)}>{chat.title || chat.username || 'Chat'}</button>
              ))}
            </div>
          </div>
        )}
      </div>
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

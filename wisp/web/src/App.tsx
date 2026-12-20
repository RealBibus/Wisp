import { useEffect, useMemo, useRef, useState } from 'react';
import type { CSSProperties } from 'react';
import {
  ApiClient, ApiError, DEFAULT_SERVER, loadServers, loadSession, saveServers,
} from './api/api';
import { CallManager, type CallState, type CallStats, type ScreenShareOptions } from './calls/calls';
import type {
  ChatDto, ClientConfigDto, LimitsDto, MessageDto, PollDto, Session, UserDto, WsEvent,
} from './types';
import {
  formatDay, isImageFile, isVideoFile, parsePoll, peerStatusColor, peerStatusText,
  playSound, prepareUpload, timeGreeting,
  type PresenceInfo,
} from './utils/utils';
import { AdminPanel } from './components/ui/AdminPanel';
import { CallOverlay } from './components/calls/CallOverlay';
import { EmojiPicker } from './components/ui/EmojiPicker';
import { TypingIndicator } from './components/chat/TypingIndicator';
import { ScrambleText } from './components/ui/ScrambleText';
import { Glyph, MdiIcon } from './components/ui/Icon';
import { PollComposer } from './components/chat/PollComposer';
import { SettingsPanel } from './components/ui/SettingsPanel';
import { ServicesPanel } from './components/ui/ServicesPanel';
import { LoginScreen } from './components/ui/LoginScreen';
import { MediaPreview } from './components/chat/MediaPreview';
import { MessageView } from './components/chat/MessageView';
import { ProfilePanel } from './components/profile/ProfilePanel';
import { ProfileCard } from './components/profile/ProfileCard';
import { VoiceRecorder } from './components/chat/VoiceRecorder';
import { IgnisService, IGNIS_ALGORITHM } from './content/ignis';
import { NoiseClientTransport } from './content/ignis/transport';
import { clearMediaCache, clearSystemCache, setMediaCacheApi, useCachedUrl } from './media/mediaCache';


function CachedAvatar({ mediaUrl, fallback }: { mediaUrl: string | null; fallback: string }) {
  const resolved = useCachedUrl(mediaUrl);
  return resolved ? <img src={resolved} alt="" /> : <>{fallback}</>;
}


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
    const client = new ApiClient(fromQuery || session?.server || DEFAULT_SERVER, session);
    // Ignis Cloud: медиа-загрузчики получают доступ к сессии (заголовки + расшифровка).
    setMediaCacheApi(client);
    return client;
  });
  const [session, setSession] = useState<Session | null>(() => loadSession());
  const [theme, setTheme] = useState<'light' | 'dark'>(() => {
    try { return localStorage.getItem('wisp.theme') === 'dark' ? 'dark' : 'light'; }
    catch { return 'light'; }
  });
  const [chatBg, setChatBg] = useState<string>(() => {
    try { return localStorage.getItem('wisp.chatBg') || ''; }
    catch { return ''; }
  });  const [chatBgDim, setChatBgDim] = useState<number>(() => {
    try {
      const stored = localStorage.getItem('wisp.chatBgDim');
      const raw = stored === null ? 0.18 : Number(stored);
      return Number.isFinite(raw) ? Math.min(0.8, Math.max(0, raw)) : 0.18;
    } catch { return 0.18; }
  });
  const [chatBgBlur, setChatBgBlur] = useState<number>(() => {
    try {
      const stored = localStorage.getItem('wisp.chatBgBlur');
      if (stored === null) return 0;
      if (stored === '1') return 16;
      const raw = Number(stored);
      return Number.isFinite(raw) ? Math.min(40, Math.max(0, raw)) : 0;
    } catch { return 0; }
  });
  const [chatBgMotion, setChatBgMotion] = useState<boolean>(() => {
    try { return localStorage.getItem('wisp.chatBgMotion') !== '0'; } catch { return true; }
  });
  const chatBgRef = useRef<HTMLDivElement | null>(null);
  const voicePanelRef = useRef<HTMLDivElement | null>(null);
  const draftInputRef = useRef<HTMLTextAreaElement | null>(null);
  const searchInputRef = useRef<HTMLInputElement | null>(null);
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
  const [showScroll, setShowScroll] = useState(false);
  const [messagesLoading, setMessagesLoading] = useState(false);
  const [uploading, setUploading] = useState(false);
  const [attachOpen, setAttachOpen] = useState(false);
  const [emojiOpen, setEmojiOpen] = useState(false);
  const attachHolderRef = useRef<HTMLDivElement>(null);



  const toggleAttach = (value: boolean) => {
    setAttachOpen(value);
    if (value) setEmojiOpen(false);
  };
  const toggleEmoji = (value: boolean) => {
    setEmojiOpen(value);
    if (value) setAttachOpen(false);
  };
  useEffect(() => {
    if (!attachOpen) return;
    const onDown = (event: MouseEvent) => {
      if (attachHolderRef.current?.contains(event.target as Node)) return;
      setAttachOpen(false);
    };
    window.addEventListener('mousedown', onDown);
    return () => window.removeEventListener('mousedown', onDown);
  }, [attachOpen]);
  const [pollOpen, setPollOpen] = useState(false);
  const attachPhotoRef = useRef<HTMLInputElement>(null);
  const attachDocRef = useRef<HTMLInputElement>(null);
  const [searchResults, setSearchResults] = useState<UserDto[]>([]);
  const [presence, setPresence] = useState<Record<string, PresenceInfo>>({});
  const [typing, setTyping] = useState<Record<string, boolean>>({});
  const [socketState, setSocketState] = useState<'offline' | 'connecting' | 'online'>('offline');
  const [preview, setPreview] = useState<{ url: string; fileName: string; kind: string } | null>(null);
  const [forwarding, setForwarding] = useState<MessageDto | null>(null);
  const [showProfileCard, setShowProfileCard] = useState(false);
  const [chatMenu, setChatMenu] = useState<{ chat: ChatDto; x: number; y: number } | null>(null);
  const [showAdmin, setShowAdmin] = useState(false);
  const [showProfile, setShowProfile] = useState(false);
  const [showSettings, setShowSettings] = useState(false);
  const [showServices, setShowServices] = useState(false);
  const [showPeer, setShowPeer] = useState(false);
  const [peerMounted, setPeerMounted] = useState(false);
  const [showConsole, setShowConsole] = useState(false);
  const [chatListWidth, setChatListWidth] = useState(226);
  const chatListWidthRef = useRef(chatListWidth);
  chatListWidthRef.current = chatListWidth;
  const sidebarAnim = useRef<number | null>(null);


  const compactSearchExpanded = useRef(false);



  useEffect(() => {
    if (showPeer) {
      setPeerMounted(true);
      return;
    }
    if (!peerMounted) return;
    const timer = window.setTimeout(() => setPeerMounted(false), 220);
    return () => window.clearTimeout(timer);
  }, [showPeer, peerMounted]);
  const [showNotif, setShowNotif] = useState(() => {
    try { return localStorage.getItem('wisp.showNotif') !== '0'; } catch { return true; }
  });
  const [notifHideText, setNotifHideText] = useState(() => {
    try { return localStorage.getItem('wisp.notifHideText') === '1'; } catch { return false; }
  });
  const [notifStyle, setNotifStyle] = useState<'native' | 'system'>(() => {
    try { return localStorage.getItem('wisp.notifStyle') === 'system' ? 'system' : 'native'; } catch { return 'native'; }
  });
  const [maxNotif, setMaxNotif] = useState<number>(() => {
    try {
      const raw = Number(localStorage.getItem('wisp.maxNotif'));
      return Number.isFinite(raw) && raw >= 1 && raw <= 5 ? Math.round(raw) : 3;
    } catch { return 3; }
  });
  const [autoDownload, setAutoDownload] = useState<boolean>(() => {
    try { return localStorage.getItem('wisp.autoDownload') !== '0'; } catch { return true; }
  });
  const [toasts, setToasts] = useState<Array<{ id: number; chatId: string; title: string; body: string }>>([]);
  const changeShowNotif = (value: boolean) => {
    setShowNotif(value);
    try { localStorage.setItem('wisp.showNotif', value ? '1' : '0'); } catch {   }
  };
  const changeNotifHideText = (value: boolean) => {
    setNotifHideText(value);
    try { localStorage.setItem('wisp.notifHideText', value ? '1' : '0'); } catch {   }
  };
  const changeNotifStyle = (value: 'native' | 'system') => {
    setNotifStyle(value);
    try { localStorage.setItem('wisp.notifStyle', value); } catch {   }
  };
  const changeMaxNotif = (value: number) => {
    const next = Math.max(1, Math.min(5, Math.round(value)));
    setMaxNotif(next);
    try { localStorage.setItem('wisp.maxNotif', String(next)); } catch {   }
  };
  const changeAutoDownload = (value: boolean) => {
    setAutoDownload(value);
    try { localStorage.setItem('wisp.autoDownload', value ? '1' : '0'); } catch {   }
  };
  const [adminSecret, setAdminSecret] = useState('');
  const [callState, setCallState] = useState<CallState>({
    phase: 'idle', withVideo: false, muted: false, deafened: false, screenSharing: false,
  });
  const [localStream, setLocalStream] = useState<MediaStream | null>(null);
  const [remoteStream, setRemoteStream] = useState<MediaStream | null>(null);
  const [callStats, setCallStats] = useState<CallStats | null>(null);
  const [showConnectionFailure, setShowConnectionFailure] = useState(false);
  const [failureSize, setFailureSize] = useState({ width: 420, height: 230 });
  const [permission, setPermission] = useState<{ title: string; body: string; icon?: string; denyLabel?: string; confirmLabel?: string } | null>(null);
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
  const ignisRef = useRef<IgnisService | null>(null);
  if (!ignisRef.current) ignisRef.current = new IgnisService();
  const ignis = ignisRef.current;

  const meId = session?.user.id || '';
  const activeChat = chats.find((chat) => chat.id === activeChatId) || null;
  const peerName = activeChat?.title || activeChat?.username || 'Chat';
  const callChat = chats.find((chat) => chat.id === callState.chatId) || null;
  const callPeerName = callChat?.title || callChat?.username || (callState.peerId ? 'Wisp call' : peerName);



  const greetingVariants = useMemo(
    () => [0, 1, 2, 3].map(() => timeGreeting(session?.user.nickname || session?.user.username)),
    [session?.user.nickname, session?.user.username],
  );
  const [greetingIndex, setGreetingIndex] = useState(0);
  useEffect(() => {
    const id = window.setInterval(() => setGreetingIndex((value) => value + 1), 9000);
    return () => window.clearInterval(id);
  }, []);
  const emptyGreeting = greetingVariants[greetingIndex % greetingVariants.length];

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

  // Ignis: identity + публикация бандла ключей при входе.
  useEffect(() => {
    if (session?.user?.id) void ignis.initialize(api, session.user.id);
  }, [api, ignis, session?.user?.id]);

  // Расшифровка одного Ignis-сообщения для показа/уведомлений.
  const ignisDecrypt = (message: MessageDto): MessageDto => {
    if (message.kind === 'ignis' || message.algorithm !== IGNIS_ALGORITHM) return message;
    const chat = chatsRef.current.find((item) => item.id === message.chatId);
    const text = ignis.tryPreview(chat, message);
    if (text === null) return { ...message, text: 'Unable to decrypt this message.' };
    return { ...message, text };
  };

  useEffect(() => {
    document.documentElement.dataset.theme = theme;
    try { localStorage.setItem('wisp.theme', theme); } catch {   }
  }, [theme]);

  useEffect(() => {
    if (status) appendConsole(status);


  }, [status]);

  useEffect(() => {
    if (callState.phase === 'idle') setCallStats(null);
  }, [callState.phase]);


  const ringRef = useRef<HTMLAudioElement | null>(null);
  useEffect(() => {
    if (callState.phase === 'incoming') {
      if (!ringRef.current) {
        ringRef.current = new Audio('/ringtone.wav');
        ringRef.current.loop = true;
      }
      ringRef.current.volume = 0.9;
      void ringRef.current.play().catch(() => {   });
    } else if (ringRef.current) {
      ringRef.current.pause();
      ringRef.current.currentTime = 0;
    }
  }, [callState.phase]);

  useEffect(() => () => {
    if (themeTimer.current !== null) window.clearTimeout(themeTimer.current);
    if (sidebarAnim.current !== null) cancelAnimationFrame(sidebarAnim.current);
  }, []);

  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key !== 'Escape') return;
      if (permission) { resolvePermission(false); return; }
      if (showConnectionFailure) { setShowConnectionFailure(false); return; }
      if (preview) { setPreview(null); return; }
      if (forwarding) { setForwarding(null); return; }
      if (showProfileCard) { setShowProfileCard(false); return; }
      if (chatMenu) { setChatMenu(null); return; }
      if (showAdmin) { setShowAdmin(false); return; }
      if (showServices) { setShowServices(false); return; }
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
  }, [permission, preview, forwarding, chatMenu, showProfileCard, showAdmin, showServices, showSettings, showProfile, showPeer, showConsole, showConnectionFailure]);

  const upsertMessage = (message: MessageDto) => {
    setMessages((previous) => {
      const exists = previous.some((item) => item.id === message.id);
      const next = exists
        ? previous.map((item) => (item.id === message.id ? message : item))
        : [...previous, message];
      return next.sort((a, b) => Date.parse(a.createdAt) - Date.parse(b.createdAt));
    });
  };



  const animateSidebar = (target: number) => {
    if (sidebarAnim.current !== null) {
      cancelAnimationFrame(sidebarAnim.current);
      sidebarAnim.current = null;
    }
    const start = chatListWidthRef.current;
    if (Math.abs(start - target) < 0.5) {
      setChatListWidth(target);
      return;
    }
    const began = performance.now();
    const duration = 190;
    const tick = (now: number) => {
      const t = Math.min(1, (now - began) / duration);
      const eased = 1 - Math.pow(1 - t, 3);
      setChatListWidth(start + (target - start) * eased);
      if (t < 1) {
        sidebarAnim.current = requestAnimationFrame(tick);
      } else {
        sidebarAnim.current = null;
      }
    };
    sidebarAnim.current = requestAnimationFrame(tick);
  };

  const selectChat = async (chatId: string) => {
    if (compactSearchExpanded.current) {
      compactSearchExpanded.current = false;
      setUserQuery('');
      setSearchResults([]);
      animateSidebar(72);
    }
    activeChatRef.current = chatId;
    setActiveChatId(chatId);
    setMessages([]);
    setPins([]);
    setReplyTo(null);
    setEditing(null);
    setMessagesLoading(true);
    try {
      const [history, pinned] = await Promise.all([
        apiRef.current.messages(chatId, 100),
        apiRef.current.pins(chatId),
      ]);
      if (activeChatRef.current !== chatId) return;
      const peer = chatsRef.current.find((item) => item.id === chatId)?.peerUserId ?? null;
      const decryptedHistory = await ignis.processIncoming(chatId, peer, history.items || []);
      const decryptedPins = await ignis.processIncoming(chatId, peer, pinned.items || [], false);
      setMessages(decryptedHistory as MessageDto[]);
      setPins(decryptedPins as MessageDto[]);
      await apiRef.current.markRead(chatId);
      setChats((items) => items.map((item) => item.id === chatId ? { ...item, unreadCount: 0 } : item));
    } catch (error) {
      setStatus(errorText(error));
    } finally {
      if (activeChatRef.current === chatId) setMessagesLoading(false);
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
    if (message.chatId === activeChatRef.current) {
      playSound('receive');
      return;
    }
    if (!showNotif) return;

    const chat = chatsRef.current.find((item) => item.id === message.chatId);
    if (chat?.mutedUntil && new Date(chat.mutedUntil).getTime() > Date.now()) return;
    const title = message.sender.nickname || message.sender.username || 'Wisp';
    setStatus(`New message from ${title}`);
    const raw = message.kind === 'text' ? message.text : message.kind;
    const body = notifHideText ? 'Text' : raw.slice(0, 110) || 'New message';
    playSound('notify');
    showNotification(title, body, message.chatId);
  };

  const showNotification = (title: string, body: string, chatId: string) => {
    if (notifStyle === 'system') {
      if (typeof Notification !== 'undefined' && Notification.permission === 'granted') {
        try {
          const notification = new Notification(title, { body, tag: chatId || undefined });
          if (chatId) {
            notification.onclick = () => {
              window.focus();
              void selectChat(chatId);
              notification.close();
            };
          }
        } catch {   }
      }
      return;
    }


    const id = Date.now() + Math.random();
    setToasts((items) => [...items.filter((item) => !chatId || item.chatId !== chatId), { id, chatId, title, body }].slice(-maxNotif));
    window.setTimeout(() => {
      setToasts((items) => items.filter((item) => item.id !== id));
    }, 6000);
  };

  const testNotification = () => {
    playSound('notify');
    showNotification('Test notification', notifHideText ? 'Text' : 'This is how new messages will look.', '');
    setStatus('Test notification shown.');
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
        if (message.kind === 'ignis') return; // служебное сообщение хендшейка
        const decrypted = ignisDecrypt(message);
        upsertMessage(decrypted);
        if (message.chatId === activeChatRef.current) {
          void apiRef.current.markRead(message.chatId);
        } else {
          setChats((items) => items.map((item) => item.id === message.chatId ? {
            ...item,
            lastMessageText: lastMessagePreview(decrypted),
            lastMessageAt: message.createdAt,
            unreadCount: message.sender.id === me ? 0 : (item.unreadCount || 0) + 1,
          } : item));
          notify(decrypted);
        }
        if (!chatsRef.current.some((item) => item.id === message.chatId)) void loadChats();
        return;
      }
      case 'message.edited':
        if (event.message) {
          const edited = event.message as MessageDto;
          if (edited.kind !== 'ignis') upsertMessage(ignisDecrypt(edited));
        }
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
      case 'message.transcript':

        setMessages((items) => items.map((item) => {
          if (item.id !== event.messageId || typeof event.text !== 'string') return item;
          return { ...item, transcript: { text: event.text, source: 'user' } };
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
      case 'chat.deleted': {
        const deletedId = (event.chatId ?? event.id) as string | undefined;
        if (!deletedId) return;
        setChats((items) => items.filter((item) => item.id !== deletedId));
        if (activeChatId === deletedId) {
          setActiveChatId(null);
          setMessages([]);
          setPins([]);
        }
        return;
      }
      case 'typing':
        if (event.chatId === activeChatRef.current && event.userId !== me) {
          const id = event.userId as string;


          setTyping((items) => ({ ...items, [id]: !event.stopped }));
          if (typingTimers.current[id]) window.clearTimeout(typingTimers.current[id]);
          if (!event.stopped) {
            typingTimers.current[id] = window.setTimeout(() => {
              setTyping((items) => ({ ...items, [id]: false }));
            }, 3000);
          } else {
            typingTimers.current[id] = 0;
          }
        }
        return;
      case 'messages.read':
        setMessages((items) => items.map((item) => (
          item.sender.id === me && Date.parse(item.createdAt) <= Date.parse(event.readAt || item.createdAt)
            ? { ...item, status: 'read' } : item
        )));
        return;
      case 'presence':
        setPresence((items) => ({
          ...items,
          [event.userId as string]: {
            online: !!event.online,
            status: typeof event.status === 'string' ? event.status : undefined,
            lastSeenAt: typeof event.lastSeenAt === 'string' ? event.lastSeenAt : undefined,
            statusUntil: typeof event.statusUntil === 'string' ? event.statusUntil : undefined,
          },
        }));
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
              && callManager.current.snapshot().phase !== 'idle'
              && callManager.current.snapshot().phase !== 'ended') {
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


  useEffect(() => {
    if (!session) return;
    let disposed = false;
    let attempts = 0;
    let failed = false;
    const noiseRef: { current: NoiseClientTransport | null } = { current: null };
    const manager = new CallManager(
      (payload) => {
        if (wsRef.current?.readyState === WebSocket.OPEN) {
          if (noiseRef.current?.ready) {
            const sealed = noiseRef.current.seal(JSON.stringify(payload));
            if (sealed) {
              wsRef.current.send(JSON.stringify({ type: 'ne', d: sealed }));
              return;
            }
          }
          wsRef.current.send(JSON.stringify(payload));
        }
      },      async () => {
        const response = await apiRef.current.rtcConfig();
        return response.iceServers || [];
      },
      setCallState,
      setLocalStream,
      setRemoteStream,
      (message) => { setStatus(message); appendConsole('call: ' + message); },
      setCallStats,
      // Ignis E2E: SDP/ICE сигналинг заворачивается в ratchet-сессию с peer'ом.
      {
        hasActiveSession: (peerId) => ignisRef.current?.hasActiveSession(peerId) ?? false,
        encryptForPeer: (peerId, text) => ignisRef.current?.encryptForPeer(peerId, text) ?? null,
        decryptForPeer: (peerId, envelope) => ignisRef.current?.decryptForPeer(peerId, envelope) ?? null,
      },
    );
    callManager.current = manager;

    const open = () => {
      if (disposed || !sessionRef.current || failed) return;
      setSocketState('connecting');
      const socket = new WebSocket(apiRef.current.wsUrl(sessionRef.current.accessToken));
      wsRef.current = socket;
      let noise: NoiseClientTransport | null = null;
      let noiseReadySid: string | null = null;
      noiseRef.current = null;
      const wsSend = (payload: Record<string, unknown>) => {
        if (wsRef.current?.readyState !== WebSocket.OPEN) return;
        if (noise?.ready) {
          const sealed = noise.seal(JSON.stringify(payload));
          if (sealed) {
            wsRef.current.send(JSON.stringify({ type: 'ne', d: sealed }));
            return;
          }
        }
        wsRef.current.send(JSON.stringify(payload));
      };
      socket.onopen = () => {
        attempts = 0;
        setSocketState('online');
        void loadChats();
        setShowConnectionFailure(false);
        appendConsole(`Realtime: connected (attempt ${attempts + 1})`);
        // Noise-канал клиент↔сервер: XX-хендшейк после подключения
        void apiRef.current.noiseServer()
          .then((bundle) => {
            if (disposed || wsRef.current !== socket) return;
            noise = new NoiseClientTransport(
              new Uint8Array(atob(bundle.x25519Pub).split('').map((c) => c.charCodeAt(0))),
              new Uint8Array(atob(bundle.xwingPub).split('').map((c) => c.charCodeAt(0))),
            );
            noiseRef.current = noise;
            socket.send(JSON.stringify({ type: 'noise.init', m1: noise.m1 }));
            appendConsole('Realtime: noise handshake started');
          })
          .catch(() => {
            appendConsole('Realtime: noise unavailable, plain transport');
          });
      };
      socket.onmessage = (event) => {
        try {
          const parsed = JSON.parse(event.data) as WsEvent & { type: string; m2?: string; d?: string };
          if (parsed.type === 'noise.accept' && noise) {
            const m3 = noise.accept(parsed.m2 || '');
            socket.send(JSON.stringify({ type: 'noise.fin', m3 }));
            return;
          }
          if (parsed.type === 'noise.ready') {
            appendConsole('Realtime: noise channel ready');
            return;
          }
          if (parsed.type === 'ne' && noise) {
            const inner = noise.open(parsed.d || '');
            if (!inner) return;
            let innerParsed: (WsEvent & { type: string }) | null = null;
            try {
              innerParsed = JSON.parse(inner) as WsEvent & { type: string };
            } catch {
              return;
            }
            if (innerParsed.type === 'noise.ready') {
              // Ignis Cloud: включаем шифрование REST на ключе этой WS-сессии
              const sid = (innerParsed as WsEvent & { type: string; sid?: string }).sid;
              if (typeof sid === 'string' && noise.restKey) {
                noiseReadySid = sid;
                apiRef.current.setCloudContext(noise.restKey, sid);
              }
              appendConsole('Realtime: noise channel ready (rest encrypted)');
              return;
            }
            handlers.current?.handleWs(innerParsed);
            return;
          }
          handlers.current?.handleWs(parsed as WsEvent);
        } catch {

        }
      };
      socket.onerror = () => socket.close();
      socket.onclose = () => {
        if (wsRef.current === socket) wsRef.current = null;
        // ключ REST-шифрования привязан к WS-сессии — сбрасываем только свой контекст
        apiRef.current.clearCloudContext(noiseReadySid ?? undefined);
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
      try { wsRef.current?.close(); } catch {   }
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


  const [, setPresenceTick] = useState(0);
  useEffect(() => {
    const timer = window.setInterval(() => setPresenceTick((value) => value + 1), 30_000);
    return () => window.clearInterval(timer);
  }, []);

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

  const copyMyId = async () => {
    setShowProfileCard(false);
    try {
      await navigator.clipboard.writeText(session?.user.id || '');
      setStatus('User ID copied.');
    } catch {
      setStatus('Could not copy the user ID.');
    }
  };

  const sendText = async () => {
    const chatId = activeChatRef.current;
    if (!chatId || !draft.trim()) return;
    setStatus('');
    const plain = draft.trim();
    try {
      if (editing) {
        if (editing.algorithm === IGNIS_ALGORITHM) {
          const chat = chatsRef.current.find((item) => item.id === chatId);
          const envelope = chat ? ignis.encryptDirect(chat, plain) : null;
          if (!envelope) {
            setStatus('Secure session is not ready yet.');
            return;
          }
          const updated = await api.editMessage(chatId, editing.id, envelope);
          ignis.rememberSent(chatId, updated.id, plain);
          upsertMessage({ ...updated, text: plain });
        } else {
          const updated = await api.editMessage(chatId, editing.id, plain);
          upsertMessage(updated);
        }
        setEditing(null);
      } else {
        const chat = chatsRef.current.find((item) => item.id === chatId);
        const outgoing = chat && ignis.isEnabled(chat) ? await ignis.prepareSend(chat, plain) : { text: plain, algorithm: 'plain', kind: 'text' };
        if (!outgoing) {
          // Текст в очереди Ignis: уйдёт после установления шифрованной сессии.
          setStatus('The message will be sent once the encrypted session is established.');
          setDraft('');
          setReplyTo(null);
          return;
        }
        const message = outgoing.algorithm === IGNIS_ALGORITHM
          ? await api.sendIgnisMessage(chatId, outgoing.text, 'text', replyTo?.id)
          : await api.sendText(chatId, outgoing.text, replyTo?.id);
        if (outgoing.algorithm === IGNIS_ALGORITHM) ignis.rememberSent(chatId, message.id, plain);
        upsertMessage({ ...message, text: plain });
      }
      setDraft('');
      setReplyTo(null);
      playSound('send');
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

  const sendSticker = async (file: string) => {
    const response = await fetch(`/stickers/${file}`);
    if (!response.ok) return;
    const blob = await response.blob();
    await uploadFile(new File([blob], `sticker-${file}`, { type: 'image/png' }));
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


  const unpinMessage = (message: MessageDto) => {
    const scope: 'me' | 'chat' = message.pinScope === 'chat' ? 'chat' : 'me';
    void pinMessage(message, scope, false);
  };

  const pollIdOf = (message: MessageDto): string => {
    const override = polls[message.id];
    if (override?.id) return override.id;
    const parsed = parsePoll(message);
    return parsed?.pollId || parsed?.id || '';
  };

  const revotePoll = async (message: MessageDto) => {
    try {
      const updated = await api.withdrawPollVote(message.chatId, pollIdOf(message));
      setPolls((items) => ({ ...items, [message.id]: updated }));
    } catch (error) {
      setStatus(errorText(error));
    }
  };

  const endPoll = async (message: MessageDto) => {
    try {
      const updated = await api.closePoll(message.chatId, pollIdOf(message));
      setPolls((items) => ({ ...items, [message.id]: updated }));
      setStatus('Poll ended.');
    } catch (error) {
      setStatus(errorText(error));
    }
  };

  const forwardMessage = async (targetChatId: string) => {
    if (!forwarding) return;
    try {
      if (forwarding.algorithm === IGNIS_ALGORITHM && forwarding.kind !== 'ignis') {
        // Ignis-сообщение сервер переслать не может: расшифровываем и шифруем заново.
        const source = chatsRef.current.find((item) => item.id === forwarding.chatId);
        const plain = ignis.tryPreview(source, forwarding);
        if (plain === null) {
          setStatus("Can't decrypt the message to forward it.");
          return;
        }
        const target = chatsRef.current.find((item) => item.id === targetChatId);
        if (target && ignis.isEnabled(target)) {
          const outgoing = await ignis.prepareSend(target, plain);
          if (!outgoing) {
            setStatus('The encrypted session with this chat is not ready yet.');
            return;
          }
          await api.sendIgnisMessage(
            targetChatId, outgoing.text, outgoing.kind === 'ignis' ? 'ignis' : 'text',
            undefined, forwarding.sender.nickname, plain.slice(0, 120));
        } else {
          await api.sendText(
            targetChatId, plain, undefined,
            forwarding.sender.nickname, plain.slice(0, 120));
        }
      } else {
        await api.forwardMessage(targetChatId, forwarding.chatId, forwarding.id);
      }
      setForwarding(null);
      setStatus('Message forwarded.');
      await loadChats();
    } catch (error) {
      setStatus(errorText(error));
    }
  };

  const toggleChatPin = async (chat: ChatDto) => {
    setChatMenu(null);
    try {
      await api.setChatPinned(chat.id, !chat.pinned);
      setChats((items) => items.map((item) => item.id === chat.id ? { ...item, pinned: !chat.pinned } : item));
      setStatus(chat.pinned ? 'Chat unpinned.' : 'Chat pinned.');
    } catch (error) {
      setStatus(errorText(error));
    }
  };

  const toggleChatMute = async (chat: ChatDto, minutes?: number) => {
    setChatMenu(null);
    try {
      const muted = minutes === undefined ? !chat.muted : true;
      await api.setChatMuted(chat.id, muted, minutes ?? null);
      const mutedUntil = muted && minutes ? new Date(Date.now() + minutes * 60_000).toISOString() : null;
      setChats((items) => items.map((item) => item.id === chat.id ? { ...item, muted, mutedUntil } : item));
      setStatus(muted ? 'Notifications muted.' : 'Notifications back on.');
    } catch (error) {
      setStatus(errorText(error));
    }
  };

  const deleteChat = async (chat: ChatDto) => {
    setChatMenu(null);
    if (!(await requestPermission('Delete chat?', `The chat with ${chat.title || chat.username || 'this user'} will be deleted for both of you, along with its history. This cannot be undone.`, { icon: '', denyLabel: 'Delete', confirmLabel: 'Cancel' }))) return;
    try {
      await api.deleteChat(chat.id);
      setChats((items) => items.filter((item) => item.id !== chat.id));
      if (activeChatId === chat.id) {
        setActiveChatId(null);
        setMessages([]);
        setPins([]);
      }
      setStatus('Chat deleted.');
      await loadChats();
    } catch (error) {
      setStatus(errorText(error));
    }
  };

  const copyChatId = async (chat: ChatDto) => {
    setChatMenu(null);
    if (!chat.peerUserId) return;
    try {
      await navigator.clipboard.writeText(chat.peerUserId);
      setStatus('User ID copied.');
    } catch {
      setStatus('Could not copy the user ID.');
    }
  };

  const insertDraftAtCaret = (text: string) => {
    const input = draftInputRef.current;
    if (!input) {
      setDraft((value) => value + text);
      return;
    }
    const start = input.selectionStart ?? draft.length;
    const end = input.selectionEnd ?? start;
    setDraft(draft.slice(0, start) + text + draft.slice(end));
    requestAnimationFrame(() => {
      input.focus();
      const caret = start + text.length;
      input.setSelectionRange(caret, caret);
    });
  };

  const startChatCall = async (chat: ChatDto) => {
    setChatMenu(null);
    if (chat.isBot) {
      setStatus('Bots cannot receive calls.');
      return;
    }
    if (!chat.peerUserId) return;
    const allowed = await requestPermission(
      'Microphone access',
      'Wisp needs access to your microphone to start a voice call. Your audio is sent peer-to-peer.',
    );
    if (!allowed) return;
    void callManager.current?.startOutgoing(chat.id, chat.peerUserId, false);
  };

  const searchSeq = useRef(0);
  const searchTimer = useRef<number | null>(null);
  const searchUsers = async (query = userQuery) => {
    const trimmed = query.trim();
    const seq = ++searchSeq.current;
    if (!trimmed) {
      setSearchResults([]);
      return;
    }
    try {
      const response = await api.searchUsers(trimmed);
      if (searchSeq.current === seq) setSearchResults(response.users || []);
    } catch (error) {
      if (searchSeq.current === seq) setStatus(errorText(error));
    }
  };
  const queueSearch = (value: string) => {
    if (searchTimer.current !== null) window.clearTimeout(searchTimer.current);
    searchTimer.current = window.setTimeout(() => { void searchUsers(value); }, 220);
  };
  const cancelSearch = () => {
    if (searchTimer.current !== null) window.clearTimeout(searchTimer.current);
    searchTimer.current = null;
    searchSeq.current += 1;
  };

  const createChat = async (username: string, secret = false) => {
    try {
      const chat = await api.createChat(username, secret);
      await loadChats();
      await selectChat(chat.id);
      cancelSearch();
      setSearchResults([]);
      setUserQuery('');
      if (secret) setStatus('Secret chat created — messages are end-to-end encrypted.');
    } catch (error) {
      setStatus(errorText(error));
    }
  };



  const autoBotOpened = useRef(false);
  useEffect(() => {
    if (!session || autoBotOpened.current) return;
    const username = new URLSearchParams(window.location.search).get('bot');
    if (!username) return;
    autoBotOpened.current = true;
    void createChat(username);
  }, [session]);

  const typingSendAt = useRef(0);
  const typingStopTimer = useRef<number | null>(null);
  const notifyTyping = (stopped = false) => {
    const chatId = activeChatRef.current;
    if (!chatId) return;
    if (!stopped) {
      const now = Date.now();
      if (now - typingSendAt.current < 1500) return;
      typingSendAt.current = now;
    } else {
      typingSendAt.current = 0;
    }
    if (typingStopTimer.current !== null) window.clearTimeout(typingStopTimer.current);
    typingStopTimer.current = null;
    void api.sendTyping(chatId, stopped).catch(() => {});
    if (!stopped) {
      typingStopTimer.current = window.setTimeout(() => notifyTyping(true), 1600);
    }
  };

  const requestPermission = (
    title: string,
    body: string,
    options?: { icon?: string; denyLabel?: string; confirmLabel?: string },
  ): Promise<boolean> => new Promise((resolve) => {
    permissionResolver.current?.(false);
    permissionResolver.current = resolve;
    setPermission({ title, body, ...options });
  });

  const resolvePermission = (allowed: boolean) => {
    permissionResolver.current?.(allowed);
    permissionResolver.current = null;
    setPermission(null);
  };

  const startCall = async (withVideo: boolean) => {
    if (activeChat?.isBot) {
      setStatus('Bots cannot receive calls.');
      return;
    }
    if (!activeChat?.peerUserId) {
      setStatus('Calls are only available in direct chats.');
      return;
    }
    const allowed = await requestPermission(
      'Microphone access',
      'Wisp needs access to your microphone to start a voice call. Your audio is sent peer-to-peer.',
    );
    if (!allowed) return;
    void callManager.current?.startOutgoing(activeChat.id, activeChat.peerUserId, withVideo);
  };

  const acceptCall = async () => {
    const allowed = await requestPermission(
      'Microphone access',
      'Wisp needs access to your microphone to accept this call. Your audio is sent peer-to-peer.',
    );
    if (!allowed) return;
    void callManager.current?.accept();
  };

  const chooseScreen = (options: ScreenShareOptions) => {
    setShareSettings(options);
    void shareScreen();
  };

  const shareScreen = async () => {
    if (callManager.current?.snapshot().screenSharing) callManager.current.toggleScreenShare();
    await callManager.current?.toggleScreenShare(shareSettings);
  };

  const stopScreenShare = () => {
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
    try { localStorage.setItem('wisp.chatBg', value); } catch {   }
  };

  const changeChatBgDim = (value: number) => {
    const next = Math.min(0.8, Math.max(0, value));
    setChatBgDim(next);
    try { localStorage.setItem('wisp.chatBgDim', String(next)); } catch {   }
  };

  const changeChatBgBlur = (value: number) => {
    const next = Math.min(40, Math.max(0, value));
    setChatBgBlur(next);
    try { localStorage.setItem('wisp.chatBgBlur', String(next)); } catch {   }
  };

  const changeChatBgMotion = (value: boolean) => {
    setChatBgMotion(value);
    try { localStorage.setItem('wisp.chatBgMotion', value ? '1' : '0'); } catch {   }
    if (!value) {
      const node = chatBgRef.current;
      node?.style.setProperty('--bg-x', '0px');
      node?.style.setProperty('--bg-y', '0px');
    }
  };



  useEffect(() => {
    if (!chatBgMotion || !chatBg) return;
    let targetX = 0;
    let targetY = 0;
    let currentX = 0;
    let currentY = 0;
    let raf = 0;
    let last = performance.now();
    const onMove = (event: MouseEvent) => {
      const nx = Math.max(-1, Math.min(1, (event.clientX / window.innerWidth - 0.5) * 2));
      const ny = Math.max(-1, Math.min(1, (event.clientY / window.innerHeight - 0.5) * 2));
      targetX = -nx * 16;
      targetY = -ny * 12;
    };
    const tick = (now: number) => {
      const dt = Math.min(0.05, Math.max(0.001, (now - last) / 1000));
      last = now;
      const ease = 1 - Math.exp(-10 * dt);
      currentX += (targetX - currentX) * ease;
      currentY += (targetY - currentY) * ease;
      const node = chatBgRef.current;
      if (node) {
        node.style.setProperty('--bg-x', `${currentX.toFixed(2)}px`);
        node.style.setProperty('--bg-y', `${currentY.toFixed(2)}px`);
      }
      raf = window.requestAnimationFrame(tick);
    };
    window.addEventListener('mousemove', onMove);
    raf = window.requestAnimationFrame(tick);
    return () => {
      window.removeEventListener('mousemove', onMove);
      window.cancelAnimationFrame(raf);
    };
  }, [chatBgMotion, chatBg]);

  const [showRestartPlate, setShowRestartPlate] = useState(false);
  const clearAppCache = () => {
    clearSystemCache();
    setStatus('System cache cleared.');
    setShowRestartPlate(true);
  };
  const clearDownloadedMedia = async () => {
    await clearMediaCache();
    setStatus('Downloaded media cleared.');
    setShowRestartPlate(true);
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
  const statusTitle = socketState === 'online' ? 'Chats · connected'
    : socketState === 'connecting' ? 'Chats · reconnecting' : 'Chats · error';
  const connectionText = socketState === 'online' ? 'Connected' : socketState === 'connecting' ? 'Connecting…' : 'Offline';
  const chatInitial = (value: string) => (value || '?')[0]?.toUpperCase() || '?';
  const avatarNode = (displayUrl: string | null | undefined, rawUrl: string | null | undefined, initials: string) => (
    <CachedAvatar
      mediaUrl={displayUrl || rawUrl ? api.mediaUrl(displayUrl || rawUrl) : null}
      fallback={chatInitial(initials)}
    />
  );

  return (
    <div className="desktop-root">
      <div className="desktop-window">
        <div className="wpf-titlebar">
          <div className="wpf-title-brand">
            <img className="wpf-logo-img" src="/logo.png" alt="Wisp" />
            <span>Wisp</span>
            { }
            <span className="wpf-title-connection">
              <i className={`wpf-conn-dot ${socketState === 'online' ? 'ok' : 'bad'}`} />
              {connectionText.toLowerCase()}
            </span>
          </div>
          <div className="wpf-title-actions">
            <button className="wpf-title-button wpf-title-services" title="Services"
                    onClick={() => { setShowServices(true); setShowProfile(false); setShowSettings(false); setShowProfileCard(false); setShowPeer(false); }}>
              <Glyph code={'\uE7C1'} size={14} /><span>Services</span>
            </button>
            <button className="wpf-title-button" title="Settings"
                    onClick={() => { setShowSettings(true); setShowServices(false); setShowProfile(false); setShowProfileCard(false); if (showPeer) setShowPeer(false); }}>
              <Glyph code={"\uE713"} size={14} />
            </button>
            <button className="wpf-title-button wpf-title-console" title="Console" onClick={() => setShowConsole((value) => !value)}>
              <Glyph code={"\uE9D9"} size={14} />
            </button>
            <button className={`wpf-title-avatar ${showProfileCard ? 'open' : ''}`} title="My profile"
                    onClick={() => { setShowProfileCard((value) => !value); setShowProfile(false); setShowSettings(false); setShowServices(false); setShowPeer(false); }}>
              {avatarNode(session.user.avatarDisplayUrl, session.user.avatarUrl, session.user.nickname || session.user.username || '')}
              {(() => {
                const status = session.user.status || 'online';
                const until = session.user.statusUntil ? new Date(session.user.statusUntil) : null;
                const active = !until || until.getTime() > Date.now();
                const colors: Record<string, string> = { online: '#3DD68C', idle: '#F0B232', dnd: '#F23F43', invisible: '#80848E' };
                if (!active) return <i className="wpf-title-status" style={{ background: colors.invisible }} />;
                return <i className="wpf-title-status" style={{ background: colors[status] || colors.online }} />;
              })()}
            </button>
          </div>
        </div>

        {showProfileCard && (
          <ProfileCard
            api={api}
            user={session.user}
            onUser={updateUser}
            onEditProfile={() => { setShowProfileCard(false); setShowProfile(true); setShowSettings(false); setShowPeer(false); }}
            onCopyId={() => void copyMyId()}
            onLogout={() => void logout()}
            onClose={() => setShowProfileCard(false)}
          />
        )}

        <div className="desktop-body">
          <div className={`wpf-main-grid ${showPeer ? 'peer-open' : ''}`}>
            <div className="wpf-chat-panel">
              {showServices ? (
                <ServicesPanel api={api} onClose={() => setShowServices(false)} />
              ) : showProfile ? (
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
                  limits={limits}
                  adminSecret={adminSecret}
                  onLimits={setLimits}
                  onOpenAdmin={() => { setShowAdmin(true); setShowSettings(false); }}
                  autoDownload={autoDownload}
                  onAutoDownload={changeAutoDownload}
                  chatBg={chatBg}
                  onChatBg={changeChatBg}
                  chatBgDim={chatBgDim}
                  onChatBgDim={changeChatBgDim}
                  chatBgBlur={chatBgBlur}
                  onChatBgBlur={changeChatBgBlur}
                  chatBgMotion={chatBgMotion}
                  onChatBgMotion={changeChatBgMotion}
                  theme={theme}
                  onToggleTheme={toggleTheme}
                  onClose={() => setShowSettings(false)}
                />
              ) : (
                <div className="wpf-chat-columns" style={{ gridTemplateColumns: `${chatListWidth}px 6px minmax(360px, 1fr)` }}>
                  <aside className={`wpf-chat-list-column ${chatListWidth < 140 ? 'compact' : ''}`}>
                    <div className="wpf-chat-list-grid">
                      <button
                        className="wpf-compact-search"
                        title="Expand and search"
                        onClick={() => { compactSearchExpanded.current = true; animateSidebar(226); setTimeout(() => searchInputRef.current?.focus(), 220); }}
                      >
                        <Glyph code={'\uE721'} size={14} />
                      </button>
                      <div className="wpf-chat-list-head">
                        <div className="wpf-chats-title" title={socketState === 'offline' ? 'Connection unavailable' : undefined}>{statusTitle}</div>
                        <div className="wpf-search-field">
                          <Glyph code="\uE721" size={12} className="search-glyph" />
                          <input
                            ref={searchInputRef}
                            value={userQuery}
                            onChange={(e) => { setUserQuery(e.target.value); queueSearch(e.target.value); }}
                            onKeyDown={(e) => {
                              if (e.key === 'Enter') {
                                e.preventDefault();
                                if (searchTimer.current !== null) { cancelSearch(); void searchUsers(); }
                                else if (searchResults.length > 0) void createChat(searchResults[0].username);
                                else void searchUsers();
                              } else if (e.key === 'Escape') {
                                cancelSearch();
                                setUserQuery('');
                                setSearchResults([]);
                              }
                            }}
                          />
                        </div>
                      </div>

                      <div className="wpf-chat-list-body">
                        {searchResults.length > 0 && (
                        <div className="wpf-global-results">
                          <div className="wpf-list-section-title">GLOBAL</div>
                          {searchResults.map((user) => (
                            <button key={user.id} onClick={() => void createChat(user.username)}>
                              <span className="global-avatar">{avatarNode(user.avatarDisplayUrl, user.avatarUrl, user.nickname || user.username)}</span>
                              <span className="global-copy">
                                <span><i>@</i><b>{user.username}</b>
                                  {user.isBot && <span className="wpf-bot-badge">Bot</span>}
                                </span>
                                <small>{user.nickname}</small>
                                {user.isBot && <small className="global-bot-hint">Bot — tap to start a chat</small>}
                                {user.showBirthDate && user.birthDate && (
                                  <small className="global-birthdate">
                                    🎂 {new Date(user.birthDate + 'T00:00:00').toLocaleDateString(undefined, { day: 'numeric', month: 'long', year: 'numeric' })}
                                  </small>
                                )}
                              </span>
                              {user.isBot ? (
                                <span
                                  className="global-bot-start"
                                  title="Start chat with bot"
                                  onClick={(event) => {
                                    event.stopPropagation();
                                    void createChat(user.username);
                                  }}
                                >
                                  Start
                                </span>
                              ) : (
                                <span
                                  className="global-secret"
                                  title="Start secret chat (end-to-end encrypted)"
                                  onClick={(event) => {
                                    event.stopPropagation();
                                    void createChat(user.username, true);
                                  }}
                                >
                                  <Glyph code="\uE72E" size={13} />
                                </span>
                              )}
                            </button>
                          ))}
                        </div>
                      )}
                      {userQuery.trim() && (
                        <div className="wpf-list-section-title wpf-chats-section-title">MY CHATS</div>
                      )}
                      <div className="wpf-chat-list">
                        {chats.filter((chat) => `${chat.title || ''} ${chat.username || ''} ${chat.lastMessageText || ''}`.toLowerCase().includes(userQuery.trim().toLowerCase())).map((chat) => {


                        const previewKind = /^(Photo|Video|File|Media)$/.test(chat.lastMessageText || '')
                          ? (chat.lastMessageText as 'Photo' | 'Video' | 'File' | 'Media')
                          : null;
                        return (
                              <button
                                key={chat.id}
                                className={`wpf-chat-item ${chat.id === activeChatId ? 'selected' : ''}`}
                                onClick={() => { void selectChat(chat.id); setShowPeer(false); }}
                                onContextMenu={(event) => {
                                  event.preventDefault();
                                  setChatMenu({ chat, x: event.clientX, y: event.clientY });
                                }}
                              >
                                <span className="wpf-select-bar" />
                                <span className="wpf-chat-avatar">
                                  {chat.kind === 'favorites' ? (
                                    <span className="favorites-avatar">
                                      <svg viewBox="0 0 24 24" width="16" height="16" aria-hidden="true">
                                        <path fill="currentColor" d="M7 3h10a2 2 0 0 1 2 2v16l-7-4.2L5 21V5a2 2 0 0 1 2-2z" />
                                      </svg>
                                    </span>
                                  ) : avatarNode(chat.avatarDisplayUrl, chat.avatarUrl, chat.title || chat.username || '')}
                                  {chat.kind !== 'favorites' && (() => {
                                    const live = presence[chat.peerUserId || ''];
                                    const color = peerStatusColor(chat, live);
                                    const visible = color !== '#80848E';
                                    return <i className="presence-dot" style={visible ? { background: color, opacity: 1 } : undefined} />;
                                  })()}
                                </span>
                                <span className="wpf-chat-copy">
                                  <b>
                                    {chat.kind === 'secret' && (
                                      <Glyph code="\uE72E" size={11} className="secret-lock" />
                                    )}
                                    {chat.title || chat.username || 'Chat'}
                                    {chat.isBot && <span className="wpf-bot-badge">Bot</span>}
                                  </b>
                                  {typing[chat.peerUserId || ''] ? <small className="typing"><TypingIndicator /></small> : (
                                    <small className={(chat.unreadCount || 0) > 0 && previewKind ? 'preview-unread' : undefined}>
                                      {previewKind && (
                                        <MdiIcon name={previewKind === 'Video' ? 'video' : previewKind === 'File' ? 'file' : 'image'} size={13} />
                                      )}
                                      {chat.lastMessageText || 'No messages yet'}
                                    </small>
                                  )}
                                </span>
                                <span className="wpf-chat-badges">
                                  {chat.muted && (
                                    <svg viewBox="0 0 24 24" width="13" height="13" className="wpf-chat-state" aria-hidden="true">
                                      <path fill="currentColor" d="M12 22a2 2 0 0 0 2-2h-4a2 2 0 0 0 2 2zm6-6v-5c0-3.1-1.6-5.6-4.5-6.3V4a1.5 1.5 0 0 0-3 0v.7C7.6 5.4 6 7.9 6 11v5l-2 2v1h16v-1l-2-2z" />
                                      <line x1="4" y1="3" x2="21" y2="20" stroke="currentColor" strokeWidth="2" />
                                    </svg>
                                  )}
                                  {chat.pinned && (
                                    <svg viewBox="0 0 24 24" width="13" height="13" className="wpf-chat-state" aria-hidden="true">
                                      <path fill="currentColor" d="M14.4 2.6 21.4 9.6l-1.9 1-.9-.3-3.6 3.6.5 3.6-1.6 1.6-4-4L5 20l-1-1 4.9-4.9-4-4L6.5 8.5l3.6.5 3.6-3.6-.3-.9 1-1.9z" />
                                    </svg>
                                  )}
                                  {(chat.unreadCount || 0) > 0 && <span className="wpf-unread">{chat.unreadCount}</span>}
                                </span>
                              </button>
                        );
                        })}
                      </div>
                    </div>
                    <div className="wpf-chat-list-footer" />
                    </div>
                  </aside>

                  <div
                    className="wpf-splitter"
                    title="Resize"
                    onPointerDown={(event) => {
                      if (sidebarAnim.current !== null) {
                        cancelAnimationFrame(sidebarAnim.current);
                        sidebarAnim.current = null;
                      }
                      compactSearchExpanded.current = false;
                      event.currentTarget.setPointerCapture(event.pointerId);
                      const startX = event.clientX;
                      const startWidth = chatListWidthRef.current;
                      let latest = startWidth;
                      const move = (next: PointerEvent) => {
                        const min = latest < 140 ? 72 : 64;
                        latest = Math.max(min, Math.min(340, startWidth + next.clientX - startX));
                        setChatListWidth(latest);
                      };
                      const up = () => {
                        window.removeEventListener('pointermove', move);
                        window.removeEventListener('pointerup', up);
                        window.removeEventListener('pointercancel', up);
                        chatListWidthRef.current = latest;


                        animateSidebar(latest < 140 ? 72 : Math.max(latest, 170));
                      };
                      window.addEventListener('pointermove', move);
                      window.addEventListener('pointerup', up);
                      window.addEventListener('pointercancel', up);
                    }}
                  />

                  <main className="wpf-thread-column">
                    <div
                      ref={chatBgRef}
                      className="wpf-chat-bg"
                      aria-hidden="true"
                      data-on={chatBg ? '1' : '0'}
                      style={{
                        ...(chatBg && !chatBg.endsWith('-video')
                          ? { backgroundImage: `url(/backgrounds/messenger-bg-${chatBg}.png)` }
                          : {}),



                        '--bg-dim': String(chatBgDim),
                        '--bg-blur': `${chatBgBlur}px`,
                      } as CSSProperties}
                    >
                      {chatBg?.endsWith('-video') && (
                        <video
                          className="wpf-chat-bg-video"
                          src={`/backgrounds/messenger-bg-${chatBg.replace(/-video$/, '')}.webm`}
                          poster={`/backgrounds/messenger-bg-${chatBg.replace(/-video$/, '')}-poster.png`}
                          autoPlay
                          loop
                          muted
                          playsInline
                        />
                      )}
                    </div>
                    {activeChat ? (
                      <div className="wpf-thread-panel">
                        <header className="wpf-thread-header">
                          <button
                            className="wpf-thread-avatar-button"
                            aria-label="View profile"
                            onClick={() => setShowPeer(true)}
                          >
                            <span className="wpf-thread-avatar">
                              {avatarNode(activeChat.avatarDisplayUrl, activeChat.avatarUrl, peerName)}
                            </span>
                          </button>
                          <div className="wpf-thread-copy">
                            <button className="wpf-thread-title" onClick={() => setShowPeer(true)}>
                              {activeChat.kind === 'secret' && (
                                <Glyph code="\uE72E" size={13} className="secret-lock" />
                              )}
                              {peerName}
                            </button>
                            <div className="wpf-thread-status">
                              {activeChat.kind === 'favorites' ? 'Saved messages'
                                : activeChat.kind === 'secret' ? 'Secret chat · end-to-end encrypted'
                                : typing[activeChat.peerUserId || ''] ? <TypingIndicator />
                                  : peerStatusText(activeChat, presence[activeChat.peerUserId || ''])}
                              {status && ` · ${status}`}
                            </div>
                          </div>
                          {activeChat.peerUserId && !activeChat.isBot && activeChat.kind !== 'favorites' && (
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
                                <button key={pin.id} className="wpf-pinned-chip" title={pin.text} onClick={() => {
                                  const el = document.getElementById(`msg-${pin.id}`);
                                  el?.scrollIntoView({ behavior: 'smooth', block: 'center' });
                                  if (el) {
                                    el.classList.add('msg-flash');
                                    window.setTimeout(() => el.classList.remove('msg-flash'), 1800);
                                  }
                                }}>
                                  <b>{pin.sender.nickname}</b>: {pin.kind === 'text' ? pin.text : pin.kind}
                                </button>
                              ))}
                            </div>
                            { }
                            <button
                              className="wpf-pinned-unpin"
                              title="Remove pin"
                              onClick={() => pins[0] && void unpinMessage(pins[0])}
                            >
                              <Glyph code={'\uE711'} size={10} />
                            </button>
                          </div>
                        )}

                        <div className="wpf-messages-wrap">
                          {messagesLoading && (
                            <div className="wpf-messages-loading">
                              <Glyph code={'\uE7E0'} size={32} className="spin" />
                              <span>Loading messages…</span>
                            </div>
                          )}
                          <div
                            className="wpf-messages-scroll"
                            ref={scrollRef}
                            onScroll={(e) => {
                              const element = e.currentTarget;
                              setShowScroll(element.scrollHeight - element.scrollTop - element.clientHeight > 300);
                            }}
                          >
                            <div className="wpf-messages-panel">
                              {messages.map((message, index) => {
                                const previous = messages[index - 1];
                                const needsDay = !previous || formatDay(previous.createdAt) !== formatDay(message.createdAt);
                                return (
                                  <div key={message.id} className="wpf-message-group" id={`msg-${message.id}`}>
                                    {needsDay && <div className="wpf-day-separator">{formatDay(message.createdAt)}</div>}
                                    <MessageView
                                      api={api}
                                      message={message}
                                      meId={meId}
                                      chats={chats}
                                      allowDeleteOthers={allowDeleteOthers}
                                      autoDownload={autoDownload}
                                      pollOverride={polls[message.id] || polls[parsePollId(message.text)]}
                                      onOpenMedia={(url, fileName, kind) => setPreview({ url, fileName, kind })}
                                      onReply={setReplyTo}
                                      onEdit={(item) => { setEditing(item); setDraft(item.text); }}
                                      onDelete={(item, everyone) => void deleteMessage(item, everyone)}
                                      onPin={(item, scope, pinned) => void pinMessage(item, scope, pinned)}
                                      onForward={setForwarding}
                                      onForwardTo={(chatId) => void forwardMessage(chatId)}
                                      onVoted={(poll) => setPolls((items) => ({ ...items, [poll.id]: poll }))}
                                      onRevote={(item) => void revotePoll(item)}
                                      onEndPoll={(item) => void endPoll(item)}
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
                              if (!element) return;

                              let last = performance.now();
                              const step = (now: number) => {
                                const dt = Math.max(1, now - last);
                                last = now;
                                const remaining = element.scrollHeight - element.scrollTop - element.clientHeight;
                                if (remaining <= 2) { setShowScroll(false); return; }
                                const perTick = Math.max(remaining * 0.24 * (dt / 16), Math.min(3, remaining));
                                element.scrollTop = Math.min(element.scrollHeight, element.scrollTop + perTick);
                                requestAnimationFrame(step);
                              };
                              requestAnimationFrame(step);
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
                                className="wpf-popup-icon"
                                title="Close"
                                onClick={() => { setReplyTo(null); setEditing(null); setDraft(''); }}
                              ><Glyph code={'\uE8BB'} size={14} /></button>
                            </div>
                          )}
                          <div className="wpf-voice-slot" ref={voicePanelRef} />
                          <div className="wpf-composer-row">
                            <div className="wpf-composer-tools">
                              <EmojiPicker onPick={insertDraftAtCaret} onPickSticker={sendSticker} open={emojiOpen} onOpenChange={toggleEmoji} />
                              <div className="wpf-attach-holder" ref={attachHolderRef}>
                                <button
                                  className={`wpf-composer-icon ${uploading ? 'busy' : ''}`}
                                  title="Attach or create a poll"
                                  onClick={() => toggleAttach(!attachOpen)}
                                >
                                  <MdiIcon name="paperclip" size={18} className={uploading ? 'spin' : ''} />
                                </button>
                                {attachOpen && (
                                  <div className="wpf-attach-menu">
                                    <button onClick={() => { setAttachOpen(false); attachPhotoRef.current?.click(); }}>
                                      <MdiIcon name="image" size={16} /> Photo or video
                                    </button>
                                    <button onClick={() => { setAttachOpen(false); attachDocRef.current?.click(); }}>
                                      <MdiIcon name="fileDocument" size={16} /> Document
                                    </button>
                                    <button onClick={() => { setAttachOpen(false); setPollOpen(true); }}>
                                      <MdiIcon name="poll" size={16} /> Poll
                                    </button>
                                  </div>
                                )}
                                <input
                                  ref={attachPhotoRef}
                                  type="file"
                                  hidden
                                  accept="image/*,video/*"
                                  onChange={(e) => {
                                    const file = e.target.files?.[0];
                                    if (file) void uploadFile(file);
                                    e.target.value = '';
                                  }}
                                />
                                <input
                                  ref={attachDocRef}
                                  type="file"
                                  hidden
                                  onChange={(e) => {
                                    const file = e.target.files?.[0];
                                    if (file) void uploadFile(file);
                                    e.target.value = '';
                                  }}
                                />
                              </div>
                            </div>
                            <textarea
                              ref={draftInputRef}
                              className="wpf-message-box"
                              value={draft}
                              maxLength={4000}
                              rows={1}
                              placeholder="Write a message…"
                              onChange={(e) => {
                                setDraft(e.target.value);

                                const el = e.currentTarget;
                                el.style.height = 'auto';
                                el.style.height = `${Math.min(132, Math.max(40, el.scrollHeight))}px`;
                                notifyTyping();
                              }}
                              onKeyDown={(e) => {
                                if (e.key === 'Enter' && !e.shiftKey) {
                                  e.preventDefault();
                                  void sendText();
                                  notifyTyping(true);
                                }
                              }}
                            />
                            <VoiceRecorder maxSeconds={maxVoiceSeconds} panelSlot={voicePanelRef} onSend={(blob, duration) => void sendVoice(blob, duration)} onAttachFile={(file) => void uploadFile(file)} />
                            <button
                              className="wpf-send-circle"
                              title="Send"
                              disabled={!activeChatId || (!draft.trim() && !editing)}
                              onClick={() => void sendText()}
                            ><MdiIcon name="send" size={18} /></button>
                          </div>
                          <PollComposer
                            api={api}
                            chatId={activeChatId}
                            open={pollOpen}
                            onOpenChange={setPollOpen}
                            onCreated={(poll) => setPolls((items) => ({ ...items, [poll.id]: poll }))}
                            onError={setStatus}
                          />
                        </div>
                      </div>
                    ) : (
                      <div className="wpf-empty-state">
                        <div className="wpf-empty-icon"><Glyph code="\uE8BD" size={20} /></div>
                        <div className="wpf-empty-title">{chats.length === 0 ? 'No chats yet' : <ScrambleText text={emptyGreeting.title} />}</div>
                        <div className="wpf-empty-text">
                          {chats.length === 0
                            ? 'Search for a friend above to start a conversation.'
                            : <ScrambleText text={emptyGreeting.sub} />}
                        </div>
                      </div>
                    )}
                  </main>
                </div>
              )}
            </div>

            {peerMounted && activeChat && (
              <aside className={`wpf-peer-panel${showPeer ? '' : ' closing'}`}>
                <div className="wpf-peer-header">
                  <b>Profile</b>
                  <button className="wpf-title-button wpf-title-close" title="Close profile" onClick={() => setShowPeer(false)}><Glyph code="\uE8BB" size={10} /></button>
                </div>
                <div className="wpf-peer-body">
                  <span className="wpf-peer-avatar">
                    {activeChat.kind === 'favorites' ? (
                      <svg viewBox="0 0 24 24" width="34" height="34" aria-hidden="true">
                        <path fill="#fff" d="M7 3h10a2 2 0 0 1 2 2v16l-7-4.2L5 21V5a2 2 0 0 1 2-2z" />
                      </svg>
                    ) : avatarNode(activeChat.avatarDisplayUrl, activeChat.avatarUrl, peerName)}
                    {activeChat.kind !== 'favorites' && (
                      <i className="wpc-status-dot" style={{ background: peerStatusColor(activeChat, presence[activeChat.peerUserId || '']) }} />
                    )}
                  </span>
                  <div className="wpf-peer-nickname">{peerName}</div>
                  <div className="wpf-peer-username">@{activeChat.username || 'user'}</div>
                  {activeChat.isBot && <div className="wpf-peer-bot-badge">BOT</div>}
                  {activeChat.kind !== 'favorites' && activeChat.peerShowBirthDate && activeChat.peerBirthDate && (
                    <div className="wpf-peer-birthdate">
                      🎂 {new Date(activeChat.peerBirthDate + 'T00:00:00').toLocaleDateString(undefined, { day: 'numeric', month: 'long', year: 'numeric' })}
                    </div>
                  )}
                  {activeChat.kind !== 'favorites' && (() => {
                    const peerId = activeChat.peerUserId || '';
                    const live = presence[peerId];
                    const label = typing[peerId] ? 'typing…' : peerStatusText(activeChat, live);
                    const color = typing[peerId] ? 'var(--accent)' : peerStatusColor(activeChat, live);
                    return (
                      <div className="wpf-peer-presence">
                        <i className="wpf-peer-presence-dot" style={{ background: color }} />
                        {typing[peerId] ? <TypingIndicator /> : label}
                      </div>
                    );
                  })()}
                  <div className="wpf-peer-divider" />
                  <div className="wpf-peer-label">ABOUT</div>
                  <div className="wpf-peer-bio">
                    {activeChat.kind === 'favorites'
                      ? 'This is your Favorites. Save messages, links and photos here so you can find them later. Only you can see this chat.'
                      : activeChat.peerBio || (activeChat.isBot ? 'Wisp bot' : 'No bio yet.')}
                  </div>
                  {activeChat.isBot ? (
                    <div className="wpf-peer-bot-note">Bots cannot receive calls.</div>
                  ) : activeChat.kind !== 'favorites' && activeChat.peerUserId && (
                    <button className="wpf-primary wpf-peer-call" onClick={() => void startChatCall(activeChat)}>
                      <Glyph code={"\uE717"} size={14} /> Call
                    </button>
                  )}
                </div>
              </aside>
            )}
          </div>

          {showConsole && (
            <div className="wpf-console-panel">
              <div className="wpf-console-toolbar">
                <button className="wpf-ghost" onClick={() => void navigator.clipboard?.writeText(consoleLines.join('\n')).catch(() => {})}>Copy</button>
                <button
                  className="wpf-ghost"
                  onClick={() => {
                    const blob = new Blob([consoleLines.join('\n')], { type: 'text/plain' });
                    const link = document.createElement('a');
                    link.href = URL.createObjectURL(blob);
                    link.download = 'wisp-web-log.txt';
                    link.click();
                    URL.revokeObjectURL(link.href);
                  }}
                >Open log</button>
                <button className="wpf-ghost" onClick={() => setConsoleLines([])}>Clear</button>
                <button className="wpf-ghost" onClick={() => setShowConsole(false)}>Close</button>
              </div>
              <pre className="wpf-console-output">{consoleLines.join('\n') || `Realtime: ${connectionText}\nServer: ${api.server}`}</pre>
              <div className="wpf-console-footer">Internal application log</div>
            </div>
          )}

          {showRestartPlate && (
            <div className="wpf-restart-plate">
              <span className="wpf-restart-copy">
                <b>Cache cleared</b>
                <small>Restart Wisp to finish freeing the storage.</small>
              </span>
              <button className="wpf-ghost" onClick={() => setShowRestartPlate(false)}>Later</button>
              <button className="wpf-primary" onClick={() => window.location.reload()}>Restart now</button>
            </div>
          )}
        </div>

        <CallOverlay
          state={callState}
          localStream={localStream}
          remoteStream={remoteStream}
          screenStream={callState.screenSharing ? callManager.current?.screenStream ?? null : null}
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
          onPlaySound={(sound) => callManager.current?.playSound(sound)}
        />

        {toasts.length > 0 && (
          <div className="wpf-notification-host">
            {toasts.length > 1 && (
              <button className="wpf-notification-dismiss-all" onClick={() => setToasts([])}>Dismiss all</button>
            )}
            {toasts.map((toast) => (
              <div
                key={toast.id}
                className="wpf-notification-card"
                role="button"
                tabIndex={0}
                onClick={() => {
                  if (toast.chatId) void selectChat(toast.chatId);
                  setToasts((items) => items.filter((item) => item.id !== toast.id));
                }}
                onKeyDown={(event) => {
                  if (event.key === 'Enter' || event.key === ' ') {
                    if (toast.chatId) void selectChat(toast.chatId);
                    setToasts((items) => items.filter((item) => item.id !== toast.id));
                  }
                }}
              >
                <span className="notification-icon"><Glyph code={"\uE7F4"} size={16} /></span>
                <span className="notification-copy">
                  <b>{toast.title}</b>
                  <small>{toast.body}</small>
                </span>
                <button
                  className="notification-close"
                  title="Dismiss"
                  onClick={(event) => {
                    event.stopPropagation();
                    setToasts((items) => items.filter((item) => item.id !== toast.id));
                  }}
                ><Glyph code={"\uE8BB"} size={10} /></button>
              </div>
            ))}
          </div>
        )}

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
              <div className="wpf-notice-head">
                <span className="wpf-notice-icon"><Glyph code={permission.icon || '\uE946'} size={20} /></span>
                <div className="wpf-modal-title">{permission.title}</div>
              </div>
              <p>{permission.body}</p>
              <div className="wpf-modal-actions">
                <button className="wpf-secondary" onClick={() => resolvePermission(false)}>{permission.denyLabel || 'Deny'}</button>
                <button className="wpf-primary" onClick={() => resolvePermission(true)}>{permission.confirmLabel || 'Allow'}</button>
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

        {chatMenu && (() => {
          const chat = chatMenu.chat;
          const mutedUntil = chat.mutedUntil ? new Date(chat.mutedUntil) : null;
          const clampX = Math.min(chatMenu.x, window.innerWidth - 240);
          const clampY = Math.min(chatMenu.y, window.innerHeight - 300);
          return (
            <>
              <div className="wpf-ctx-backdrop" onMouseDown={() => setChatMenu(null)} onContextMenu={(e) => { e.preventDefault(); setChatMenu(null); }} />
              <div className="wpf-ctx-menu" style={{ left: clampX, top: clampY }} onMouseDown={(e) => e.stopPropagation()}>
                <button className="wpf-ctx-item" onClick={() => void toggleChatPin(chat)}>
                  <svg viewBox="0 0 24 24" width="15" height="15" aria-hidden="true">
                    <path fill="currentColor" d="M14.4 2.6 21.4 9.6l-1.9 1-.9-.3-3.6 3.6.5 3.6-1.6 1.6-4-4L5 20l-1-1 4.9-4.9-4-4L6.5 8.5l3.6.5 3.6-3.6-.3-.9 1-1.9z" />
                  </svg>
                  {chat.pinned ? 'Unpin chat' : 'Pin chat'}
                </button>
                <div className="wpf-ctx-sub-wrap">
                  <button className="wpf-ctx-item wpf-ctx-parent">
                    <svg viewBox="0 0 24 24" width="15" height="15" aria-hidden="true">
                      <path fill="currentColor" d="M12 22a2 2 0 0 0 2-2h-4a2 2 0 0 0 2 2zm6-6v-5c0-3.1-1.6-5.6-4.5-6.3V4a1.5 1.5 0 0 0-3 0v.7C7.6 5.4 6 7.9 6 11v5l-2 2v1h16v-1l-2-2z" />
                    </svg>
                    {chat.muted ? 'Unmute' : 'Mute'}
                    <span className="wpf-ctx-chevron">›</span>
                  </button>
                  <div className="wpf-ctx-submenu">
                    {chat.muted ? (
                      <button className="wpf-ctx-item sub danger" onClick={() => void toggleChatMute(chat)}>
                        <svg viewBox="0 0 24 24" width="15" height="15" className="danger-icon" aria-hidden="true">
                          <path fill="currentColor" d="M12 22a2 2 0 0 0 2-2h-4a2 2 0 0 0 2 2zm6-6v-5c0-3.1-1.6-5.6-4.5-6.3V4a1.5 1.5 0 0 0-3 0v.7C7.6 5.4 6 7.9 6 11v5l-2 2v1h16v-1l-2-2z" />
                          <line x1="4" y1="3" x2="21" y2="20" stroke="currentColor" strokeWidth="2" />
                        </svg>
                        {(() => {
                          if (!mutedUntil) return 'Muted until I turn it back';
                          const left = mutedUntil.getTime() - Date.now();
                          if (left <= 0) return 'Mute expired';
                          const minutes = Math.floor(left / 60000);
                          return minutes >= 60 ? `Muted, ${Math.floor(minutes / 60)}h ${minutes % 60}m left` : `Muted, ${minutes}m left`;
                        })()}
                      </button>
                    ) : (
                      <>
                        <button className="wpf-ctx-item sub" onClick={() => void toggleChatMute(chat)}>Mute until I turn it back</button>
                        <button className="wpf-ctx-item sub" onClick={() => void toggleChatMute(chat, 30)}>For 30 minutes</button>
                        <button className="wpf-ctx-item sub" onClick={() => void toggleChatMute(chat, 60)}>For 1 hour</button>
                        <button className="wpf-ctx-item sub" onClick={() => void toggleChatMute(chat, 480)}>For 8 hours</button>
                        <button className="wpf-ctx-item sub" onClick={() => void toggleChatMute(chat, 1440)}>For 24 hours</button>
                      </>
                    )}
                  </div>
                </div>
                <div className="wpf-ctx-sep" />
                {chat.kind !== 'favorites' && !chat.isBot && (
                  <button className="wpf-ctx-item" onClick={() => void startChatCall(chat)}>
                    <Glyph code={''} size={15} />
                    Start call
                  </button>
                )}
                {chat.kind !== 'favorites' && chat.username && (
                  <button className="wpf-ctx-item" onClick={() => { setChatMenu(null); void createChat(chat.username!, true); }}>
                    <Glyph code="" size={15} />
                    Start secret chat
                  </button>
                )}
                <button className="wpf-ctx-item" onClick={() => void copyChatId(chat)}>
                  <Glyph code={''} size={15} />
                  Copy user ID
                </button>
                <div className="wpf-ctx-sep" />
                {chat.kind !== 'favorites' && (
                  <button className="wpf-ctx-item danger" onClick={() => void deleteChat(chat)}>
                    <Glyph code={''} size={15} />
                    Delete chat
                  </button>
                )}
              </div>
            </>
          );
        })()}
        {forwarding && (
          <div className="wpf-modal-backdrop" onMouseDown={() => setForwarding(null)}>
            <div className="wpf-forward-picker" onMouseDown={(e) => e.stopPropagation()}>
              <header><b>Forward message</b><button onClick={() => setForwarding(null)}><Glyph code={"\uE8BB"} size={12} /></button></header>
              <div className="wpf-forward-list">
                {chats.filter((chat) => chat.id !== forwarding.chatId).map((chat) => (
                  <button key={chat.id} className="wpf-forward-row" onClick={() => void forwardMessage(chat.id)}>
                    <span className="wpf-forward-avatar">
                      {chat.kind === 'favorites' ? (
                        <svg viewBox="0 0 24 24" width="15" height="15" aria-hidden="true">
                          <path fill="#fff" d="M7 3h10a2 2 0 0 1 2 2v16l-7-4.2L5 21V5a2 2 0 0 1 2-2z" />
                        </svg>
                      ) : avatarNode(chat.avatarDisplayUrl, chat.avatarUrl, chat.title || chat.username || '')}
                    </span>
                    <b>{chat.title || chat.username || 'Chat'}</b>
                    <Glyph code={"\uE72A"} size={12} className="wpf-forward-arrow" />
                  </button>
                ))}
              </div>
              <button className="wpf-secondary wpf-forward-cancel" onClick={() => setForwarding(null)}>Cancel</button>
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

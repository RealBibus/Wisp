import { useEffect, useState } from 'react';
import type { CSSProperties } from 'react';
import type { ApiClient } from '../../api/api';
import type { BotButtonDto, ChatDto, MessageDto, PollDto } from '../../types';
import { formatClock, formatDuration, parseCallLog } from '../../utils/utils';
import { Glyph } from '../ui/Icon';
import { LinkPreview } from './LinkPreview';
import { MediaMessage } from './MediaMessage';
import { PollMessage } from './PollMessage';
import { RichText } from './RichText';
import { VoiceMessage } from './VoiceMessage';
import { useCachedUrl } from '../../media/mediaCache';

const IGNIS_VERSION = 1;
const placeholderStyle: CSSProperties = { opacity: 0.55, fontStyle: 'italic' };

/**
 * Плейсхолдер только для будущих версий Ignis. GOST — текущий at-rest
 * алгоритм сервера, поэтому его сообщения рендерятся обычным текстом.
 */
function IgnisBody({ message }: { message: MessageDto }) {
  const algorithm = message.algorithm || '';
  if (algorithm.startsWith('ignis-v')) {
    const version = Number.parseInt(algorithm.slice('ignis-v'.length), 10);
    if (Number.isFinite(version) && version > IGNIS_VERSION) {
      return <div style={placeholderStyle}>Update Wisp to see this message.</div>;
    }
  }
  return <RichText text={message.text || ''} />;
}

interface Props {
  api: ApiClient;
  message: MessageDto;
  meId: string;
  chats: ChatDto[];
  allowDeleteOthers: boolean;
  autoDownload: boolean;
  pollOverride?: PollDto;
  onOpenMedia: (url: string, fileName: string, kind: string) => void;
  onReply: (message: MessageDto) => void;
  onEdit: (message: MessageDto) => void;
  onDelete: (message: MessageDto, forEveryone: boolean) => void;
  onPin: (message: MessageDto, scope: 'me' | 'chat', pinned: boolean) => void;
  onForward: (message: MessageDto) => void;
  onForwardTo: (chatId: string) => void;
  onVoted: (poll: PollDto) => void;
  onRevote?: (message: MessageDto) => void;
  onEndPoll?: (message: MessageDto) => void;
  onOpenPeer?: () => void;
}

type MenuView = 'main' | 'delete' | 'pin' | 'forward';

function shorten(value: string | null | undefined, max: number): string {
  const oneLine = (value || '').replace(/[\r\n]/g, ' ').trim();
  return oneLine.length <= max ? oneLine : `${oneLine.slice(0, max - 1)}…`;
}

function replyPreview(text: string | null | undefined): string {
  const value = (text || '').trimStart();
  if (!value.startsWith('{')) return text || '';
  if (value.includes('durationSec') && (value.includes('path') || value.includes('url'))) return 'Voice message';
  if (value.includes('status') && value.includes('durationSec')) return 'Call';
  if (value.includes('pollId') || value.includes('question')) return 'Poll';
  if (value.includes('sizeBytes') && value.includes('fileName')) return 'Attachment';
  return text || '';
}

export function MessageView(props: Props) {
  const { api, message, meId } = props;
  const own = message.sender?.id === meId;
  const special = ['voice', 'photo', 'video', 'file', 'poll', 'call'].includes(message.kind);
  const [menu, setMenu] = useState<{ x: number; y: number; view: MenuView } | null>(null);
  const [callbackPending, setCallbackPending] = useState(false);

  const handleBotButton = async (button: BotButtonDto) => {
    if (button.url) {
      window.open(button.url, '_blank', 'noopener,noreferrer');
      return;
    }
    if (!button.callbackData || callbackPending) return;
    setCallbackPending(true);
    try {
      await api.botCallback(message.sender.id, message.id, button.callbackData);
    } catch {
      // Callback failed — the server will surface errors via status if needed.
    } finally {
      setCallbackPending(false);
    }
  };

  useEffect(() => {
    if (!menu) return;
    const close = () => setMenu(null);
    const onKey = (event: KeyboardEvent) => { if (event.key === 'Escape') close(); };
    window.addEventListener('mousedown', close);
    window.addEventListener('keydown', onKey);
    return () => {
      window.removeEventListener('mousedown', close);
      window.removeEventListener('keydown', onKey);
    };
  }, [menu]);

  const senderName = message.sender?.nickname || message.sender?.username || '?';
  const senderIsBot = !own && props.chats.some(
    (chat) => chat.peerUserId === message.sender?.id && !!chat.isBot,
  );;
  const status = message.pending ? 'Uploading…'
    : message.status === 'sending' ? 'Sending…'
      : message.status === 'read' ? 'Read'
        : message.status === 'sent' ? 'Sent' : '';

  return (
    <div
      className={`wpf-message-row ${own ? 'own' : ''}`}
      title="Right-click for actions"
      onContextMenu={(event) => {
        event.preventDefault();
        setMenu({ x: Math.min(event.clientX, window.innerWidth - 248), y: Math.min(event.clientY, window.innerHeight - 200), view: 'main' });
      }}
    >
      <div className="wpf-message-line">
        {!own && (
          <span className="wpf-message-avatar-wrap">
            <button
              type="button"
              className="message-avatar message-avatar-button"
              title="Open profile"
              onClick={() => props.onOpenPeer?.()}
            >
              {message.sender?.avatarDisplayUrl || message.sender?.avatarUrl
                ? <MessageAvatar api={props.api} url={message.sender.avatarDisplayUrl || message.sender.avatarUrl!} />
                : (senderName[0] || '?').toUpperCase()}
            </button>
            {senderIsBot && <span className="wpf-bot-badge">Bot</span>}
          </span>
        )}
        <div className={`wpf-message-bubble ${message.pinScope ? 'pinned' : ''}`}>
        {message.forwardedFromSenderNickname && (
          <div className="wpf-forward-card">
            <div className="wpf-forward-header">
              <Glyph code="\uE8C2" size={11} />
              <b>Forwarded from {message.forwardedFromSenderNickname}</b>
            </div>
            <div className="wpf-forward-text">{shorten(replyPreview(message.forwardedFromText), 140)}</div>
          </div>
        )}
        {message.replyTo && (
          <div className="wpf-reply-quote">
            <b>{message.replyTo.senderNickname || 'Reply'}</b>
            <div>{shorten(replyPreview(message.replyTo.text), 120)}</div>
          </div>
        )}
        <div className="wpf-message-content">
          {message.kind === 'voice' && <VoiceMessage api={api} message={message} autoDownload={props.autoDownload} />}
          {(message.kind === 'photo' || message.kind === 'video' || message.kind === 'file')
            && (
              <MediaMessage
                api={api}
                message={message}
                onOpen={props.onOpenMedia}
                autoDownload={props.autoDownload}
                insetTop={!!message.forwardedFromSenderNickname || !!message.replyTo}
              />
            )}
          {message.kind === 'poll'
            && <PollMessage api={api} message={message} pollOverride={props.pollOverride} onVoted={props.onVoted} />}
          {message.kind === 'call' && <CallLog message={message} />}
          {!special && message.kind === 'bot_callback' && (
            <div className="wpf-bot-callback-note">{message.text || 'Button pressed'}</div>
          )}
          {!special && message.kind !== 'bot_callback' && <IgnisBody message={message} />}
          {!special && <LinkPreview api={api} text={message.text || ''} own={own} />}
        </div>
        {message.buttons && message.buttons.length > 0 && (
          <div className="wpf-bot-buttons">
            {message.buttons.map((button, index) => (
              <button
                key={index}
                type="button"
                className={`wpf-bot-button ${button.style || 'secondary'}`}
                disabled={callbackPending}
                onClick={() => void handleBotButton(button)}
              >
                {button.text}
              </button>
            ))}
          </div>
        )}
        {message.pending && (
          <div className="wpf-upload-progress">
            <input type="range" min={0} max={100} value={Math.round((message.progress || 0) * 100)} disabled aria-label="Upload progress" />
            <span>{Math.round((message.progress || 0) * 100)}%</span>
          </div>
        )}
        <div className="wpf-message-footer">
          {message.pinScope && (
            <Glyph
              code="\uE718"
              size={10}
              className="pin-glyph"
              title={message.pinScope === 'chat' ? 'Pinned for both of you' : 'Pinned for you'}
            />
          )}
          <span className="wpf-message-time">
            {formatClock(message.createdAt)}{message.editedAt ? ' edited' : ''}
          </span>
          {own && status && <span className="wpf-message-status">  {status}</span>}
        </div>
        </div>
      </div>

      {menu && (
        <div
          className="wpf-message-actions"
          style={{ left: menu.x, top: menu.y }}
          onMouseDown={(event) => event.stopPropagation()}
        >
          <div className="wpf-message-actions-head">
            <span>{menu.view === 'main' ? 'MESSAGE ACTIONS' : menu.view === 'delete' ? 'DELETE MESSAGE' : menu.view === 'pin' ? 'PIN MESSAGE' : 'FORWARD MESSAGE'}</span>
            <button className="wpf-popup-icon" onClick={() => setMenu(null)}><Glyph code="\uE8BB" size={12} /></button>
          </div>
          <div className="wpf-message-actions-separator" />
          {menu.view === 'main' && (
            <>
              <Action code="\uE8CA" label="Reply" onClick={() => { props.onReply(message); setMenu(null); }} />
              {message.kind === 'text' && (
                <Action code="" label="Copy Text" onClick={() => { void navigator.clipboard?.writeText(message.text).catch(() => {}); setMenu(null); }} />
              )}
              {own && !special && <Action code="\uE70F" label="Edit" onClick={() => { props.onEdit(message); setMenu(null); }} />}
              <Action code="\uE72A" label="Forward" onClick={() => setMenu({ ...menu, view: 'forward' })} />
              <Action code="\uE718" label={message.pinScope ? 'Unpin' : 'Pin'} onClick={() => setMenu({ ...menu, view: 'pin' })} />
              {props.pollOverride && !props.pollOverride.closed && props.pollOverride.myVoteOptionId && (
                <Action code="" label="Re-vote" onClick={() => { props.onRevote?.(message); setMenu(null); }} />
              )}
              {props.pollOverride && !props.pollOverride.closed && own && (
                <Action code="" label="End poll" onClick={() => { props.onEndPoll?.(message); setMenu(null); }} />
              )}
              <Action code="\uE74D" label="Delete" danger onClick={() => setMenu({ ...menu, view: 'delete' })} />
            </>
          )}
          {menu.view === 'delete' && (
            <>
              <Action code="\uE74D" label="Delete for me" onClick={() => { props.onDelete(message, false); setMenu(null); }} />
              {(own || props.allowDeleteOthers) && (
                <Action code="\uE74D" label="Delete for everyone" danger onClick={() => { props.onDelete(message, true); setMenu(null); }} />
              )}
              <Action code="\uE72B" label="Back" onClick={() => setMenu({ ...menu, view: 'main' })} />
            </>
          )}
          {menu.view === 'pin' && (
            <>
              {message.pinScope && (
                <Action
                  code="\uE77A"
                  label={message.pinScope === 'chat' ? 'Unpin for me and peer' : 'Unpin for me'}
                  onClick={() => { props.onPin(message, message.pinScope || 'me', false); setMenu(null); }}
                />
              )}
              <Action code="\uE718" label="Pin for me" onClick={() => { props.onPin(message, 'me', true); setMenu(null); }} />
              <Action code="\uE718" label="Pin for me and peer" onClick={() => { props.onPin(message, 'chat', true); setMenu(null); }} />
              <Action code="\uE72B" label="Back" onClick={() => setMenu({ ...menu, view: 'main' })} />
            </>
          )}
          {menu.view === 'forward' && (
            <>
              <div className="wpf-forward-hint">Select chat</div>
              <div className="wpf-forward-list">
                {props.chats.map((chat) => (
                  <button key={chat.id} onClick={() => { props.onForwardTo(chat.id); setMenu(null); }}>
                    {chat.title || chat.username || 'Chat'}
                  </button>
                ))}
              </div>
              <Action code="\uE72B" label="Back" onClick={() => setMenu({ ...menu, view: 'main' })} />
            </>
          )}
        </div>
      )}
    </div>
  );
}

function Action({ code, label, onClick, danger }: { code: string; label: string; onClick: () => void; danger?: boolean }) {
  return (
    <button className={`wpf-message-action ${danger ? 'danger' : ''}`} onClick={onClick}>
      <Glyph code={code} size={14} />
      <span>{label}</span>
    </button>
  );
}

function CallLog({ message }: { message: MessageDto }) {
  const call = parseCallLog(message);
  const who = message.sender?.nickname || message.sender?.username || 'Someone';
  const missed = call.status === 'missed' || call.status === 'cancelled';
  const title = missed ? 'Missed call' : call.status === 'declined' ? 'Call declined' : 'Call ended';
  const subtitle = missed ? `From ${who}`
    : call.status === 'declined' ? `By ${who}`
      : call.durationSec ? `Duration ${formatDuration(call.durationSec)}` : `With ${who}`;
  return (
    <div className={`wpf-call-log ${missed ? 'missed' : ''}`}>
      <span className="call-log-icon"><Glyph code="\uE717" size={16} /></span>
      <span className="call-log-copy"><b>{title}</b><small>{subtitle}</small></span>
    </div>
  );
}

/** Аватар пользователя в сообщении: через Ignis Cloud (useCachedUrl расшифровывает ign2). */
function MessageAvatar({ api, url }: { api: ApiClient; url: string }) {
  const cached = useCachedUrl(api.mediaUrl(url));
  return <img src={cached} alt="" />;
}

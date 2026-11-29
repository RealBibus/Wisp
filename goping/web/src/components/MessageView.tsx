import type { ApiClient } from '../api';
import type { MessageDto, PollDto } from '../types';
import { formatClock, formatDuration, parseCallLog } from '../utils';
import { Icon } from './Icon';
import { MediaMessage } from './MediaMessage';
import { PollMessage } from './PollMessage';
import { RichText } from './RichText';
import { VoiceMessage } from './VoiceMessage';

interface Props {
  api: ApiClient;
  message: MessageDto;
  meId: string;
  allowDeleteOthers: boolean;
  pollOverride?: PollDto;
  onOpenMedia: (url: string, fileName: string, kind: string) => void;
  onReply: (message: MessageDto) => void;
  onEdit: (message: MessageDto) => void;
  onDelete: (message: MessageDto, forEveryone: boolean) => void;
  onPin: (message: MessageDto, scope: 'me' | 'chat', pinned: boolean) => void;
  onForward: (message: MessageDto) => void;
  onVoted: (poll: PollDto) => void;
}

export function MessageView(props: Props) {
  const { api, message, meId } = props;
  const own = message.sender?.id === meId;
  const special = message.kind !== 'text';

  return (
    <div className={`message-row ${own ? 'own' : ''}`}>
      <div className="message-bubble">
        {message.forwardedFromSenderNickname && (
          <div className="forwarded-label">Forwarded from {message.forwardedFromSenderNickname}</div>
        )}
        {message.replyTo && (
          <div className="reply-preview">
            <b>{message.replyTo.senderNickname || 'Reply'}</b>
            <RichText text={message.replyTo.text || 'Attachment'} />
          </div>
        )}
        <div className="message-content">
          {message.kind === 'voice' && <VoiceMessage api={api} message={message} />}
          {(message.kind === 'photo' || message.kind === 'video' || message.kind === 'file')
            && <MediaMessage api={api} message={message} onOpen={props.onOpenMedia} />}
          {message.kind === 'poll'
            && <PollMessage api={api} message={message} pollOverride={props.pollOverride} onVoted={props.onVoted} />}
          {message.kind === 'call' && <CallLog message={message} />}
          {!special && <RichText text={message.text || ''} />}
        </div>
        <div className="message-meta">
          <span>{formatClock(message.createdAt)}</span>
          {message.editedAt && <span>· edited</span>}
          {own && <span>· {message.status === 'read' ? 'read' : 'sent'}</span>}
          {message.pinScope && <span>· pinned</span>}
        </div>
      </div>

      <div className="message-actions">
        <button title="Reply" onClick={() => props.onReply(message)}><Icon name="reply" size={15} /></button>
        <button title="Copy text" onClick={() => void navigator.clipboard?.writeText(message.text)}><Icon name="copy" size={15} /></button>
        {!special && own && <button title="Edit" onClick={() => props.onEdit(message)}><Icon name="edit" size={15} /></button>}
        <button title="Forward" onClick={() => props.onForward(message)}><Icon name="forward" size={15} /></button>
        <button
          title={message.pinScope ? 'Unpin' : 'Pin'}
          onClick={() => props.onPin(message, message.pinScope || 'chat', !message.pinScope)}
        >
          <Icon name="pin" size={15} />
        </button>
        {(own || props.allowDeleteOthers) && (
          <button title="Delete for everyone" onClick={() => props.onDelete(message, true)}><Icon name="trash" size={15} /></button>
        )}
        <button title="Delete for me" onClick={() => props.onDelete(message, false)}><Icon name="close" size={15} /></button>
      </div>
    </div>
  );
}

function CallLog({ message }: { message: MessageDto }) {
  const call = parseCallLog(message);
  const duration = call.durationSec ? ` · ${formatDuration(call.durationSec)}` : '';
  const text = call.status === 'missed' || call.status === 'cancelled'
    ? `Missed call${duration}`
    : call.status === 'declined'
      ? 'Call declined'
      : `Call ended${duration}`;
  return <span className="call-log"><Icon name="phone" size={14} /> {text}</span>;
}

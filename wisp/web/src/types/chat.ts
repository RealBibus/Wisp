import type { PollOption } from './poll';

export interface ChatDto {
  id: string;
  kind: 'direct' | 'favorites' | string;
  title?: string;
  username?: string | null;
  avatarUrl?: string | null;
  avatarDisplayUrl?: string | null;
  createdAt?: string;
  peerUserId?: string | null;
  lastMessageText?: string | null;
  lastMessageAt?: string | null;
  peerOnline?: boolean;
  peerLastSeenAt?: string | null;
  peerStatus?: string | null;
  peerTyping?: boolean;
  unreadCount?: number;
  pinned?: boolean;
  muted?: boolean;
  mutedUntil?: string | null;
  peerBirthDate?: string | null;
  peerShowBirthDate?: boolean;
  peerBio?: string | null;
  isBot?: boolean;
  systemBot?: boolean;
}

export interface MessageSender {
  id: string;
  username?: string;
  nickname?: string;
  avatarUrl?: string | null;
  avatarDisplayUrl?: string | null;
}

export interface ReplyToDto {
  id: string;
  text?: string;
  senderNickname?: string;
}

export interface BotButtonDto {
  text: string;
  callbackData?: string | null;
  url?: string | null;
  style?: 'primary' | 'secondary' | 'danger' | string | null;
}

export interface MessageDto {
  id: string;
  chatId: string;
  sender: MessageSender;
  text: string;
  algorithm?: string;
  kind: string;
  createdAt: string;
  replyTo?: ReplyToDto | null;
  status?: string;
  pinScope?: 'me' | 'chat' | null;
  editedAt?: string | null;
  progress?: number;
  pending?: boolean;
  forwardedFromSenderNickname?: string | null;
  forwardedFromText?: string | null;
  buttons?: BotButtonDto[];
  callbackData?: string | null;

  transcript?: { text: string; source: string } | null;
}

export interface ChatListResponse {
  items: ChatDto[];
  nextCursor?: string | null;
}

export interface MessageListResponse {
  items: MessageDto[];
  nextCursor?: string | null;
}

export interface LinkPreviewDto {
  url: string;
  host: string;
  title: string;
  thumbnail?: string | null;
}

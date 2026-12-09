export interface UserDto {
  id: string;
  username: string;
  nickname: string;
  bio?: string;
  avatarUrl?: string | null;
  avatarDisplayUrl?: string | null;
  createdAt?: string;
  updatedAt?: string;
  online?: boolean;
  lastSeenAt?: string | null;
  status?: string | null;
  statusUntil?: string | null;
}

export interface AuthResponse {
  user: UserDto;
  tokenType?: string;
  accessToken: string;
  refreshToken: string;
  expiresIn?: number;
  expiresAt?: string;
}

export interface Session {
  server: string;
  user: UserDto;
  accessToken: string;
  refreshToken: string;
  expiresAt: number;
}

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
  /** Расшифровка голосового (гипотеза модели или правка пользователя). */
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

export interface LimitsDto {
  maxTextLength: number;
  maxVoiceSeconds: number;
  maxCallMinutes: number;
  maxFileBytes: number;
}

export interface ClientConfigDto {
  allowDeleteOthersMessages: boolean;
  limits: LimitsDto;
}

export interface LinkPreviewDto {
  url: string;
  host: string;
  title: string;
  thumbnail?: string | null;
}

export interface PollOption {
  id: string;
  text: string;
  votes?: number;
  voters?: string[];
}

export interface PollDto {
  id: string;
  question: string;
  options: PollOption[];
  totalVotes?: number;
  closed?: boolean;
  votedOptionIdSet?: boolean;
  myVoteOptionId?: string | null;
}

export interface AdminTokenDto {
  id: string;
  label?: string | null;
  createdAt?: string;
  lastUsedAt?: string | null;
  revokedAt?: string | null;
}

export interface VoicePayload {
  path?: string;
  url?: string;
  durationSec?: number;
}

export interface MediaPayload {
  url?: string;
  path?: string;
  fileName?: string;
  filename?: string;
  sizeBytes?: number;
  size?: number;
  mime?: string;
  contentType?: string;
  media?: MediaPayload;
  payload?: MediaPayload;
}

export interface PollPayload {
  pollId?: string;
  id?: string;
  question?: string;
  text?: string;
  options?: Array<string | PollOption>;
  poll?: PollPayload;
  payload?: PollPayload;
}

export interface CallLogPayload {
  status?: string;
  durationSec?: number;
}

export interface WsEvent {
  type: string;
  [key: string]: any;
}

export interface ApiErrorBody {
  code?: string;
  message?: string;
  details?: unknown;
  requestId?: string;
}

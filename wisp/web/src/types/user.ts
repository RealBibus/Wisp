export interface UserDto {
  id: string;
  username: string;
  nickname: string;
  bio?: string;
  avatarUrl?: string | null;
  avatarDisplayUrl?: string | null;
  bannerUrl?: string | null;
  createdAt?: string;
  updatedAt?: string;
  online?: boolean;
  lastSeenAt?: string | null;
  status?: string | null;
  statusUntil?: string | null;
  birthDate?: string | null;
  showBirthDate?: boolean;
  isBot?: boolean;
}

export interface SessionDto {
  id: string;
  device?: string | null;
  platform?: string | null;
  ip?: string | null;
  city?: string | null;
  userAgent?: string | null;
  createdAt?: string;
  lastSeenAt?: string | null;
  current?: boolean;
}

export interface TelegramAuthDto {
  id: number;
  first_name: string;
  last_name?: string;
  username?: string;
  photo_url?: string;
  auth_date: number;
  hash: string;
}

export interface TelegramStartDto {
  link: string;
  state: string;
  expiresAt: string;
}

export interface TelegramPollResponse {
  status: 'pending' | 'ready' | 'expired' | 'error';
  auth?: AuthResponse;
}

export interface BotDto {
  id: string;
  name: string;
  description?: string | null;
  createdAt?: string;
  botUserId?: string;
  username?: string | null;
  greeting?: string | null;
  capabilities?: string | null;
}

export interface WallpaperDto {
  id: string;
  title: string;
  author: string;
  authorUsername: string;
  thumbnailData: string;
  settingsJson: string;
  createdAt: string;
  downloads: number;
}

export interface CreateBotResponse {
  bot: BotDto;
  apiKey: string;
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

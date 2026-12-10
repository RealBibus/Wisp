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
